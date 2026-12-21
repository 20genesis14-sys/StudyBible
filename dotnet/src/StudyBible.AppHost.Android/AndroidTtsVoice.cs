using System;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Speech.Tts;
using Java.Util;
using StudyBible.Core;

namespace StudyBible.AppHost.Android;

/// <summary>
/// System TextToSpeech voice of the Android host (Stage 4 M5), the .NET counterpart of the
/// Flutter SystemVoiceBackend (lib/voice/voice_system.dart): prepares the engine for a BCP 47
/// language and the speech rate of the stored setting, speaks one verse at a time and reports
/// the end of the utterance from the progress listener. A device without a TTS engine or
/// without the voice of the language never prepares, so the player shows the missing-engine
/// notice instead of throwing.
/// </summary>
internal sealed class AndroidTtsVoice : ITtsVoice
{
    private const string Tag = "StudyBibleTts";

    private readonly Context _context;
    private readonly TaskCompletionSource<bool> _init = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TextToSpeech? _engine;
    private TaskCompletionSource<bool>? _utterance;
    private string _utteranceId = string.Empty;
    private int _sequence;
    private double _rate = TtsVoiceDefaults.Rate;
    private bool _disposed;

    public AndroidTtsVoice(Context context)
    {
        _context = context.ApplicationContext ?? context;
    }

    public async Task<bool> PrepareAsync(string language, double rate)
    {
        if (_disposed)
        {
            return false;
        }
        try
        {
            _engine ??= new TextToSpeech(_context, new InitListener(_init));
        }
        catch (Exception e)
        {
            global::Android.Util.Log.Error(Tag, "TTS ctor failed: " + e.Message);
            return false;
        }
        bool ready;
        try
        {
            ready = await _init.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
        if (!ready || _engine is null || _disposed)
        {
            global::Android.Util.Log.Warn(Tag, "TTS engine not ready (init=" + ready + ")");
            return false;
        }
        try
        {
            Locale locale = Locale.ForLanguageTag(language) ?? Locale.Default!;
            LanguageAvailableResult available = _engine.IsLanguageAvailable(locale);
            global::Android.Util.Log.Info(Tag, "prepare " + language + " rate " + rate + " -> " + available);
            if (available == LanguageAvailableResult.MissingData || available == LanguageAvailableResult.NotSupported)
            {
                return false;
            }
            _engine.SetLanguage(locale);
            _rate = TtsScript.ClampRate(rate);
            _engine.SetSpeechRate((float)TtsScript.EngineRate(_rate));
            _engine.SetPitch(1.0f);
            _engine.SetOnUtteranceProgressListener(new ProgressListener(this));
            return true;
        }
        catch (Exception e)
        {
            global::Android.Util.Log.Error(Tag, "prepare failed: " + e.Message);
            return false;
        }
    }

    public Task<bool> SpeakAsync(string text, CancellationToken cancellation)
    {
        TextToSpeech? engine = _engine;
        if (engine is null || _disposed)
        {
            return Task.FromResult(false);
        }
        global::Android.Util.Log.Info(Tag, "speak " + text.Length + " chars");
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _utterance = done;
        string id = "sb-" + Interlocked.Increment(ref _sequence);
        _utteranceId = id;
        try
        {
            // The engine rejects the phrase right at the call (ERROR / STOPPED), the same way
            // the Flutter SystemVoiceBackend turns r == 0 into an immediate reject.
            OperationResult result = engine.Speak(text, QueueMode.Flush, null, id);
            if (result != OperationResult.Success)
            {
                global::Android.Util.Log.Warn(Tag, "speak rejected " + result);
                done.TrySetResult(false);
                return done.Task;
            }
        }
        catch (Exception e)
        {
            global::Android.Util.Log.Error(Tag, "speak failed: " + e.Message);
            done.TrySetResult(false);
            return done.Task;
        }
        _ = WatchUtteranceAsync(done, id, TtsScript.UtteranceTimeoutMs(text.Length, _rate));
        return done.Task;
    }

    /// <summary>An engine that never reports the end of a phrase (nor an error) must not stall
    /// the queue in Playing: a phrase that outlives its watchdog counts as rejected. The limit
    /// scales with the length of the phrase and the speech rate, so a long verse read slowly is
    /// never cut off as if the engine had failed.</summary>
    private static async Task WatchUtteranceAsync(TaskCompletionSource<bool> done, string id, int timeoutMs)
    {
        try
        {
            await Task.Delay(timeoutMs).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return;
        }
        if (done.TrySetResult(false))
        {
            global::Android.Util.Log.Warn(Tag, "utterance " + id + " timed out after " + timeoutMs + " ms");
        }
    }

    public void Stop()
    {
        _utterance?.TrySetResult(false);
        try
        {
            _engine?.Stop();
        }
        catch (Exception)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _utterance?.TrySetResult(false);
        _init.TrySetResult(false);
        try
        {
            _engine?.Stop();
            _engine?.Shutdown();
        }
        catch (Exception)
        {
        }
        _engine = null;
    }

    private void Finish(string? utteranceId, bool spoken)
    {
        global::Android.Util.Log.Info(Tag, "utterance " + utteranceId + " done=" + spoken);
        // A late callback of an interrupted verse must not complete the next one.
        if (utteranceId is not null && !string.Equals(utteranceId, _utteranceId, StringComparison.Ordinal))
        {
            return;
        }
        _utterance?.TrySetResult(spoken);
    }

    private sealed class InitListener : Java.Lang.Object, TextToSpeech.IOnInitListener
    {
        private readonly TaskCompletionSource<bool> _init;

        public InitListener(TaskCompletionSource<bool> init) => _init = init;

        public void OnInit(OperationResult status) => _init.TrySetResult(status == OperationResult.Success);
    }

    private sealed class ProgressListener : UtteranceProgressListener
    {
        private readonly AndroidTtsVoice _voice;

        public ProgressListener(AndroidTtsVoice voice) => _voice = voice;

        public override void OnStart(string? utteranceId)
        {
        }

        public override void OnDone(string? utteranceId) => _voice.Finish(utteranceId, true);

        // Old API 21 shape of the callback; the binding only exposes this overload.
#pragma warning disable CS0672
        public override void OnError(string? utteranceId) => _voice.Finish(utteranceId, false);
#pragma warning restore CS0672

        public override void OnStop(string? utteranceId, bool interrupted) => _voice.Finish(utteranceId, false);
    }
}
