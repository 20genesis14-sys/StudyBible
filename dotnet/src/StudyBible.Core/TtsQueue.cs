using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StudyBible.Core;

/// <summary>
/// Speech voice port for chapter read-aloud (ADR 0010, Stage 4 M5): the platform adapter
/// speaks one phrase and reports when it is done. Port of the Flutter VoiceBackend
/// (lib/voice/voice_backend.dart) narrowed to what the system synthesizer offers: no
/// mid-phrase pause, no prefetch, no word marks.
/// </summary>
public interface ITtsVoice
{
    /// <summary>Pick the engine voice for a BCP 47 language and the speech rate; false when
    /// the engine is missing or has no voice for the language.</summary>
    Task<bool> PrepareAsync(string language, double rate);

    /// <summary>Speak one phrase; completes true when it was spoken to the end and false when
    /// the engine rejected the text or the phrase was cut off by <see cref="Stop"/>.</summary>
    Task<bool> SpeakAsync(string text, CancellationToken cancellation);

    /// <summary>Cut off the current phrase.</summary>
    void Stop();

    /// <summary>Release the engine.</summary>
    void Dispose();
}

/// <summary>Voice of a platform without a speech engine: never prepares, says nothing.</summary>
public sealed class UnavailableTtsVoice : ITtsVoice
{
    public Task<bool> PrepareAsync(string language, double rate) => Task.FromResult(false);

    public Task<bool> SpeakAsync(string text, CancellationToken cancellation) => Task.FromResult(false);

    public void Stop()
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>What the reader shows when read-aloud cannot go on.</summary>
public enum TtsNotice
{
    /// <summary>Nothing to report.</summary>
    None,

    /// <summary>No synthesizer or no voice for the language: the player says so and does not play.</summary>
    NoEngine,

    /// <summary>The engine rejected a verse even after the one retry.</summary>
    Rejected,
}

/// <summary>State the media session mirrors: position in the queue and whether sound plays.</summary>
public sealed record TtsMediaState(int Index, int Total, ushort? Verse, bool Playing);

/// <summary>
/// Queue and transitions of chapter read-aloud (Stage 4 M5): a faithful port of the queue
/// part of ReaderTtsService (apps/studybible-flutter/lib/reader/tts_service.dart) without
/// the platform and UI dependencies — pure types, driven synchronously by tests with a fake
/// <see cref="ITtsVoice"/>. The voice only "says a phrase"; this class owns the verse queue,
/// pause / resume / next / previous and the media-session state.
/// </summary>
public sealed class TtsQueue : IDisposable
{
    private readonly object _gate = new();
    private ITtsVoice? _voice;
    private IReadOnlyList<TtsLine> _lines = Array.Empty<TtsLine>();
    private int _index;
    private int _epoch;
    private bool _playing;
    private bool _paused;
    private ushort? _verse;
    private TtsNotice _notice = TtsNotice.None;

    /// <summary>Fired after every change of the queue state; the reader re-reads the properties.</summary>
    public event Action? Changed;

    /// <summary>Fired when the verse being read changes: the reader scrolls to it.</summary>
    public event Action<ushort>? VerseChanged;

    /// <summary>Fired with the state the media session mirrors (notification, media buttons).</summary>
    public event Action<TtsMediaState>? Media;

    /// <summary>Fired when the session is closed and the notification has to go.</summary>
    public event Action? MediaCleared;

    public bool Playing
    {
        get
        {
            lock (_gate)
            {
                return _playing;
            }
        }
    }

    public bool Paused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    /// <summary>Verse being read, null when idle.</summary>
    public ushort? Verse
    {
        get
        {
            lock (_gate)
            {
                return _verse;
            }
        }
    }

    public int Index
    {
        get
        {
            lock (_gate)
            {
                return _index;
            }
        }
    }

    public TtsNotice Notice
    {
        get
        {
            lock (_gate)
            {
                return _notice;
            }
        }
    }

    public IReadOnlyList<TtsLine> Lines
    {
        get
        {
            lock (_gate)
            {
                return _lines;
            }
        }
    }

    /// <summary>Id of the active voice ('system'), empty while nothing is loaded.</summary>
    public string BackendId { get; private set; } = string.Empty;

    private int Epoch
    {
        get
        {
            lock (_gate)
            {
                return _epoch;
            }
        }
    }

    /// <summary>
    /// Start reading <paramref name="lines"/> from <paramref name="from"/>. The voice is
    /// prepared first; a voice without the engine or the voice of the language stops here
    /// with <see cref="TtsNotice.NoEngine"/> and an empty queue state instead of throwing.
    /// </summary>
    public async Task StartAsync(ITtsVoice voice, string language, double rate,
        IReadOnlyList<TtsLine> lines, int from = 0, string backendId = "system")
    {
        if (voice is null || lines is null || lines.Count == 0)
        {
            return;
        }
        // The start itself is a generation: a chapter switch or a stop that lands while the
        // voice is still preparing cancels it, and its voice is released unsaid.
        int epoch;
        lock (_gate)
        {
            epoch = ++_epoch;
        }
        bool ready;
        try
        {
            ready = await voice.PrepareAsync(language, TtsScript.ClampRate(rate)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            ready = false;
        }
        ITtsVoice? previous = null;
        bool stale;
        lock (_gate)
        {
            stale = _epoch != epoch;
            if (!stale)
            {
                previous = _voice;
                _voice = voice;
                BackendId = backendId;
                if (!ready)
                {
                    _playing = false;
                    _paused = false;
                    _verse = null;
                    _notice = TtsNotice.NoEngine;
                }
                else
                {
                    _lines = lines;
                    _index = 0;
                    _notice = TtsNotice.None;
                }
            }
        }
        if (stale)
        {
            voice.Dispose();
            return;
        }
        // A failed prepare still replaces the voice: the previous engine is released either way.
        if (!ready)
        {
            previous?.Stop();
        }
        previous?.Dispose();
        Changed?.Invoke();
        if (!ready)
        {
            MediaCleared?.Invoke();
            return;
        }
        // The generation of this start is the epoch taken before PrepareAsync: a cancel that
        // landed anywhere since (even while the previous voice was being disposed) still wins,
        // and RunAsync checks that epoch under the lock before the first phrase.
        await RunAsync(Math.Clamp(from, 0, lines.Count - 1), epoch).ConfigureAwait(false);
    }

    /// <summary>Queue of <paramref name="lines"/> from <paramref name="start"/>; each call is
    /// a new generation, so the loop of the previous one dies at its next step.</summary>
    private Task SpeakFromAsync(int start)
    {
        int epoch;
        lock (_gate)
        {
            epoch = ++_epoch;
        }
        return RunAsync(start, epoch);
    }

    /// <summary>Speak the queue from <paramref name="start"/> under generation
    /// <paramref name="epoch"/>, which the caller already made current. A generation that is no
    /// longer current (cancelled, stopped, replaced) returns before the lock is left, so it
    /// never speaks and never raises the playing state.</summary>
    private async Task RunAsync(int start, int epoch)
    {
        ITtsVoice? voice;
        int count;
        lock (_gate)
        {
            if (_epoch != epoch)
            {
                return;
            }
            voice = _voice;
            count = _lines.Count;
            if (voice is null || count == 0)
            {
                return;
            }
            _playing = true;
            _paused = false;
            _notice = TtsNotice.None;
        }
        voice.Stop();
        Changed?.Invoke();
        bool failed = false;
        for (int i = start; i < count; i++)
        {
            TtsLine line;
            lock (_gate)
            {
                if (_epoch != epoch)
                {
                    break;
                }
                _index = i;
                line = _lines[i];
                _verse = line.Verse;
            }
            Changed?.Invoke();
            Media?.Invoke(new TtsMediaState(i, count, line.Verse, true));
            VerseChanged?.Invoke(line.Verse);
            bool ok = await voice.SpeakAsync(line.Text, CancellationToken.None).ConfigureAwait(false);
            if (!ok && Epoch == epoch)
            {
                // The stop of an interrupted verse may still be running: the service gives the
                // engine a quarter second before it declares the verse rejected.
                await Task.Delay(250).ConfigureAwait(false);
                if (Epoch == epoch)
                {
                    ok = await voice.SpeakAsync(line.Text, CancellationToken.None).ConfigureAwait(false);
                }
            }
            if (!ok)
            {
                failed = true;
                break;
            }
        }
        // A cancelled generation (stop, pause, seek) also returns false — an engine fault is
        // only reported by the generation that is still the current one.
        bool current;
        lock (_gate)
        {
            current = _epoch == epoch && _playing;
            if (failed && current)
            {
                _notice = TtsNotice.Rejected;
            }
        }
        if (failed && current)
        {
            Changed?.Invoke();
        }
        if (current)
        {
            Finish();
        }
    }

    /// <summary>The queue ran out (or a rejected verse ended it): idle and silent, but the
    /// notice of this run stays on screen until the next start or a manual stop.</summary>
    private void Finish()
    {
        ITtsVoice? voice;
        lock (_gate)
        {
            _epoch++;
            voice = _voice;
            _playing = false;
            _paused = false;
            _verse = null;
        }
        voice?.Stop();
        Changed?.Invoke();
        MediaCleared?.Invoke();
    }

    /// <summary>Pause at the verse boundary: the system voice cannot pause mid-phrase, so the
    /// phrase is cut off and resume starts the verse again.</summary>
    public void Pause()
    {
        bool changed = false;
        ITtsVoice? voice;
        lock (_gate)
        {
            if (!_playing || _paused)
            {
                return;
            }
            _epoch++;
            _paused = true;
            voice = _voice;
            changed = true;
        }
        voice?.Stop();
        if (!changed)
        {
            return;
        }
        Changed?.Invoke();
        PushMedia(false);
    }

    /// <summary>Resume from the verse that was being read.</summary>
    public void Resume()
    {
        int index;
        lock (_gate)
        {
            if (!_playing || !_paused)
            {
                return;
            }
            index = _index;
        }
        _ = SpeakFromAsync(index);
    }

    /// <summary>Move by <paramref name="dir"/> verses: paused only shifts the position, playing
    /// speaks the new verse at once (lib/reader/tts_service.dart seek).</summary>
    public void Seek(int dir)
    {
        if (!Playing)
        {
            return;
        }
        int target = Index + dir;
        Move(target);
    }

    /// <summary>Jump to queue index <paramref name="index"/> (the progress slider): an index
    /// outside the queue clamps to the first or last verse, as the Flutter reader does
    /// (lib/reader/tts_service.dart slide).</summary>
    public void Slide(int index)
    {
        if (!Playing)
        {
            return;
        }
        Move(Math.Clamp(index, 0, Math.Max(0, Lines.Count - 1)));
    }

    /// <summary>Drop a start that is still preparing (a chapter switch): its voice never
    /// speaks and is released when the prepare returns.</summary>
    public void CancelPending()
    {
        lock (_gate)
        {
            _epoch++;
        }
    }

    private void Move(int target)
    {
        int index;
        int count;
        bool paused;
        lock (_gate)
        {
            if (!_playing || _lines.Count == 0)
            {
                return;
            }
            if (target < 0 || target >= _lines.Count)
            {
                return;
            }
            if (!_paused)
            {
                index = target;
                count = _lines.Count;
                paused = false;
            }
            else
            {
                _index = target;
                _verse = _lines[target].Verse;
                index = target;
                count = _lines.Count;
                paused = true;
            }
        }
        if (!paused)
        {
            _ = SpeakFromAsync(index);
            return;
        }
        Changed?.Invoke();
        Media?.Invoke(new TtsMediaState(index, count, _lines[index].Verse, false));
        VerseChanged?.Invoke(_lines[index].Verse);
    }

    /// <summary>Stop reading and clear the session (the notification goes away).</summary>
    public void Stop()
    {
        ITtsVoice? voice;
        lock (_gate)
        {
            _epoch++;
            voice = _voice;
            _playing = false;
            _paused = false;
            _verse = null;
            _notice = TtsNotice.None;
        }
        voice?.Stop();
        Changed?.Invoke();
        MediaCleared?.Invoke();
    }

    public void Dispose()
    {
        ITtsVoice? voice;
        lock (_gate)
        {
            _epoch++;
            voice = _voice;
            _voice = null;
            _playing = false;
            _paused = false;
            _verse = null;
        }
        voice?.Dispose();
        MediaCleared?.Invoke();
    }

    private void PushMedia(bool playing)
    {
        int index;
        int count;
        ushort? verse;
        lock (_gate)
        {
            index = _index;
            count = _lines.Count;
            verse = _verse;
        }
        Media?.Invoke(new TtsMediaState(index, count, verse, playing));
    }
}
