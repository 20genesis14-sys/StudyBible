using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.UI;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>State the read-aloud player bar draws (Stage 4 M5).</summary>
public sealed record TtsView(
    bool Playing,
    bool Paused,
    int Index,
    ushort? Verse,
    int Total,
    string BackendId,
    TtsNotice Notice)
{
    public static TtsView Idle { get; } = new(false, false, 0, null, 0, string.Empty, TtsNotice.None);

    /// <summary>The reading session is on: the bar shows the verse controls instead of the start pill.</summary>
    public bool Active => Playing;

    /// <summary>The bar has something to say while idle: the engine is missing or a verse was rejected.</summary>
    public bool HasNotice => Notice != TtsNotice.None;
}

/// <summary>
/// Read-aloud of the reading screen (Stage 4 M5), the shell side of ReaderTtsService
/// (apps/studybible-flutter/lib/reader/tts_service.dart): it owns the verse queue of the open
/// chapter, the player state the bar draws and the media session of the platform. The
/// reading screen only mounts it: <see cref="SetChapter"/> on every build, one bar node from
/// <see cref="AppHost"/>, and the controls of that bar call the methods here.
/// </summary>
public sealed class TtsReadAloud : IDisposable
{
    private readonly TtsQueue _queue = new();
    private string _book = string.Empty;
    private int _chapter;
    private string _translation = string.Empty;
    private string _title = string.Empty;
    private string _language = string.Empty;
    private Chapter? _chapterData;
    private bool _disposed;

    public TtsReadAloud()
    {
        _queue.Changed += Publish;
        _queue.VerseChanged += verse => VerseRequested?.Invoke(verse);
        _queue.Media += state => TtsHost.Platform.UpdateMedia(_title, state.Index, state.Total, state.Verse, state.Playing);
        _queue.MediaCleared += () => TtsHost.Platform.ClearMedia();
    }

    /// <summary>Player state; the bar subscribes by reading it during a build.</summary>
    public State<TtsView> View { get; } = new(TtsView.Idle);

    /// <summary>Verse being read: the reading screen scrolls to it.</summary>
    public event Action<ushort>? VerseRequested;

    /// <summary>The queue the player is walking (empty while idle).</summary>
    public TtsQueue Queue => _queue;

    /// <summary>
    /// Tell the player which chapter is open: book code, chapter number, translation id, the
    /// chapter title for the media session, the module language (picks the voice and whether
    /// the verse text is accented) and the loaded chapter itself. Switching to another chapter
    /// stops a running reading: the queue belongs to the chapter it was started in.
    /// </summary>
    public void SetChapter(string book, int chapter, string translation, string title, string? moduleLanguage, Chapter? chapterData)
    {
        bool moved = !string.Equals(book, _book, StringComparison.Ordinal)
            || chapter != _chapter
            || !string.Equals(translation, _translation, StringComparison.Ordinal);
        _book = book ?? string.Empty;
        _chapter = chapter;
        _translation = translation ?? string.Empty;
        _title = title ?? string.Empty;
        _language = moduleLanguage ?? string.Empty;
        _chapterData = chapterData;
        if (moved)
        {
            // A reading of the old chapter stops, and a start still preparing is dropped:
            // the queue of the previous chapter must never begin to speak.
            _queue.CancelPending();
            if (_queue.Playing || _queue.Paused)
            {
                _queue.Stop();
            }
        }
    }

    /// <summary>Start / stop button of the bar (lib/reader/reader_controller.dart _toggleTts).</summary>
    public void Toggle()
    {
        if (_queue.Playing || _queue.Paused)
        {
            _queue.Stop();
            return;
        }
        StartChapter();
    }

    /// <summary>Start the queue of the open chapter from its first verse.</summary>
    public void StartChapter()
    {
        if (_disposed || _chapterData is null)
        {
            return;
        }
        var lines = TtsScript.FromChapter(_chapterData, _language, TtsHost.Accentor(), TtsHost.Dictionary());
        if (lines.Count == 0)
        {
            return;
        }
        var (_, rate) = TtsHost.Preferences();
        ITtsVoice voice = TtsHost.Platform.CreateVoice();
        TtsHost.Platform.EnsurePermission();
        TtsHost.Platform.SetCallbacks(Pause, Resume, () => Seek(-1), () => Seek(1), Stop);
        _ = RunAsync(voice, rate, lines);
    }

    private async Task RunAsync(ITtsVoice voice, double rate, IReadOnlyList<TtsLine> lines)
    {
        try
        {
            await _queue.StartAsync(voice, TtsScript.LanguageTag(_language), rate, lines, 0, TtsScript.SystemBackendId).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A voice that throws must not take the reader down: the queue state stays idle
            // and the bar shows the start pill again.
            Publish();
        }
    }

    public void Pause() => _queue.Pause();

    public void Resume() => _queue.Resume();

    /// <summary>Step by verses: paused moves the position, playing speaks the new verse.</summary>
    public void Seek(int direction) => _queue.Seek(direction);

    /// <summary>Progress jump to the queue index (the slider).</summary>
    public void Slide(int index) => _queue.Slide(index);

    public void Stop() => _queue.Stop();

    /// <summary>Dismiss the notice of a failed start (the bar hides the message).</summary>
    public void DismissNotice()
    {
        if (_queue.Playing || _queue.Paused)
        {
            return;
        }
        // Stop() clears the notice and nothing else is playing.
        _queue.Stop();
    }

    private void Publish()
    {
        IReadOnlyList<TtsLine> lines = _queue.Lines;
        View.Value = new TtsView(
            _queue.Playing,
            _queue.Paused,
            _queue.Index,
            _queue.Verse,
            _queue.Notice == TtsNotice.NoEngine ? 0 : lines.Count,
            _queue.BackendId,
            _queue.Notice);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _queue.Dispose();
    }
}
