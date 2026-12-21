using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Read-aloud queue (Stage 4 M5): the Core port of ReaderTtsService's queue and media state
/// (apps/studybible-flutter/lib/reader/tts_service.dart). Driven with a fake voice, so the
/// transitions — start, verse advance, pause at a boundary, resume, next / previous, slide,
/// stop, a missing engine and a rejected verse — are proven without a platform synthesizer.
/// StartAsync completes when the whole queue has been read, so the tests that interrupt a
/// reading start it without awaiting and wait for the state they need.
/// </summary>
public class TtsQueueTests
{
    private sealed class FakeVoice : ITtsVoice
    {
        private TaskCompletionSource<bool>? _pending;

        public bool Ready { get; set; } = true;

        /// <summary>When set, PrepareAsync waits for it: lets a test act while a start is preparing.</summary>
        public TaskCompletionSource<bool>? PrepareGate { get; set; }

        public bool AutoFinish { get; set; }

        public Queue<bool>? Outcomes { get; set; }

        public List<string> Spoken { get; } = new();

        public int PreparedRate { get; private set; } = -1;

        public string PreparedLanguage { get; private set; } = string.Empty;

        public int Stops { get; private set; }

        public bool Disposed { get; private set; }

        public async Task<bool> PrepareAsync(string language, double rate)
        {
            PreparedLanguage = language;
            PreparedRate = (int)Math.Round(rate * 100);
            if (PrepareGate is not null)
            {
                await PrepareGate.Task.ConfigureAwait(false);
            }
            return Ready;
        }

        public Task<bool> SpeakAsync(string text, CancellationToken cancellation)
        {
            Spoken.Add(text);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending = tcs;
            if (AutoFinish)
            {
                bool ok = Outcomes is null || Outcomes.Count == 0 || Outcomes.Dequeue();
                tcs.TrySetResult(ok);
            }
            return tcs.Task;
        }

        public void Finish(bool ok = true) => _pending?.TrySetResult(ok);

        public void Stop()
        {
            Stops++;
            _pending?.TrySetResult(false);
        }

        /// <summary>Runs inside Dispose: lets a test land a cancel in that window.</summary>
        public Action? OnDispose { get; set; }

        public void Dispose()
        {
            Disposed = true;
            OnDispose?.Invoke();
        }
    }

    private static List<TtsLine> Lines(params ushort[] verses)
    {
        var lines = new List<TtsLine>();
        foreach (ushort v in verses)
        {
            lines.Add(new TtsLine(v, "text " + v));
        }
        return lines;
    }

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(5);
        }
        Assert.True(condition(), "condition was not reached in time");
    }

    [Fact]
    public async Task Start_reads_every_verse_in_order_and_ends_idle()
    {
        var voice = new FakeVoice { AutoFinish = true };
        using var queue = new TtsQueue();
        var verses = new List<ushort>();
        var media = new List<TtsMediaState>();
        queue.VerseChanged += verses.Add;
        queue.Media += media.Add;

        await queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2, 3));

        Assert.Equal(new[] { "text 1", "text 2", "text 3" }, voice.Spoken);
        Assert.Equal(new ushort[] { 1, 2, 3 }, verses);
        Assert.Equal(3, media.Count);
        Assert.Equal(new TtsMediaState(0, 3, 1, true), media[0]);
        Assert.Equal(new TtsMediaState(1, 3, 2, true), media[1]);
        Assert.Equal(new TtsMediaState(2, 3, 3, true), media[2]);
        Assert.False(queue.Playing);
        Assert.False(queue.Paused);
        Assert.Null(queue.Verse);
        Assert.Equal("ru-RU", voice.PreparedLanguage);
        Assert.Equal(100, voice.PreparedRate);
        Assert.Equal("system", queue.BackendId);
    }

    [Fact]
    public async Task Start_from_an_index_reads_the_rest_of_the_chapter()
    {
        var voice = new FakeVoice { AutoFinish = true };
        using var queue = new TtsQueue();

        await queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2, 3), from: 1);

        Assert.Equal(new[] { "text 2", "text 3" }, voice.Spoken);
    }

    [Fact]
    public async Task Start_clamps_the_rate_of_the_voice()
    {
        var voice = new FakeVoice { AutoFinish = true };
        using var queue = new TtsQueue();

        await queue.StartAsync(voice, "en-US", 9.0, Lines(1));

        Assert.Equal("en-US", voice.PreparedLanguage);
        Assert.Equal(160, voice.PreparedRate);
    }

    [Fact]
    public async Task Missing_engine_reports_no_engine_and_does_not_play()
    {
        var voice = new FakeVoice { Ready = false };
        using var queue = new TtsQueue();
        bool cleared = false;
        queue.MediaCleared += () => cleared = true;

        await queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));

        Assert.Equal(TtsNotice.NoEngine, queue.Notice);
        Assert.False(queue.Playing);
        Assert.False(queue.Paused);
        Assert.Null(queue.Verse);
        Assert.True(cleared);
        Assert.Empty(voice.Spoken);
    }

    [Fact]
    public async Task Empty_queue_is_a_no_op()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();

        await queue.StartAsync(voice, "ru-RU", 1.0, Array.Empty<TtsLine>());

        Assert.Equal(TtsNotice.None, queue.Notice);
        Assert.False(queue.Playing);
        Assert.Empty(voice.Spoken);
    }

    [Fact]
    public async Task The_unavailable_voice_never_speaks()
    {
        using var queue = new TtsQueue();
        var voice = new UnavailableTtsVoice();

        await queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));

        Assert.Equal(TtsNotice.NoEngine, queue.Notice);
        Assert.False(queue.Playing);
    }

    [Fact]
    public async Task Pause_cuts_the_phrase_and_resume_repeats_the_verse()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        var run = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));
        await Until(() => voice.Spoken.Count == 1);

        queue.Pause();
        Assert.True(queue.Playing);
        Assert.True(queue.Paused);
        Assert.Equal((ushort)1, queue.Verse);
        Assert.True(voice.Stops >= 1);

        queue.Resume();
        await Until(() => voice.Spoken.Count == 2);
        Assert.Equal(new[] { "text 1", "text 1" }, voice.Spoken);
        Assert.False(queue.Paused);
        voice.Finish();
        await Until(() => voice.Spoken.Count == 3);
        Assert.Equal("text 2", voice.Spoken[2]);
        voice.Finish();
        await Until(() => !queue.Playing);
        await run;
        Assert.Null(queue.Verse);
    }

    [Fact]
    public async Task Pause_while_a_phrase_is_cut_off_does_not_report_a_rejection()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));
        await Until(() => voice.Spoken.Count == 1);

        queue.Pause();
        await Task.Delay(60);

        Assert.Equal(TtsNotice.None, queue.Notice);
        Assert.Single(voice.Spoken);
    }

    [Fact]
    public async Task Seek_while_playing_jumps_to_the_neighbour_verse()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2, 3));
        await Until(() => voice.Spoken.Count == 1);

        queue.Seek(1);
        await Until(() => voice.Spoken.Count == 2);
        Assert.Equal("text 2", voice.Spoken[1]);
        Assert.Equal((ushort)2, queue.Verse);

        queue.Seek(-1);
        await Until(() => voice.Spoken.Count == 3);
        Assert.Equal("text 1", voice.Spoken[2]);
        Assert.Equal((ushort)1, queue.Verse);
    }

    [Fact]
    public async Task Seek_past_the_ends_is_ignored()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1));
        await Until(() => voice.Spoken.Count == 1);

        queue.Seek(-1);
        queue.Seek(1);
        await Task.Delay(40);

        Assert.Single(voice.Spoken);
        Assert.Equal((ushort)1, queue.Verse);
    }

    [Fact]
    public async Task Seek_while_paused_only_shifts_the_position()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2, 3));
        await Until(() => voice.Spoken.Count == 1);
        queue.Pause();
        var verses = new List<ushort>();
        var media = new List<TtsMediaState>();
        queue.VerseChanged += verses.Add;
        queue.Media += media.Add;

        queue.Seek(1);

        Assert.Equal((ushort)2, queue.Verse);
        Assert.Equal(1, queue.Index);
        Assert.True(queue.Paused);
        Assert.Single(voice.Spoken);
        Assert.Equal(new ushort[] { 2 }, verses);
        Assert.Equal(new TtsMediaState(1, 3, 2, false), media[0]);
    }

    [Fact]
    public async Task Slide_clamps_to_the_ends_and_speaks_the_clamped_verse()
    {
        // lib/reader/tts_service.dart slide: i = i.clamp(0, len - 1), then speak.
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2, 3));
        await Until(() => voice.Spoken.Count == 1);

        queue.Slide(99);
        await Until(() => voice.Spoken.Count == 2);
        Assert.Equal("text 3", voice.Spoken[1]);
        Assert.Equal(2, queue.Index);
        Assert.Equal((ushort)3, queue.Verse);

        queue.Slide(-5);
        await Until(() => voice.Spoken.Count == 3);
        Assert.Equal("text 1", voice.Spoken[2]);
        Assert.Equal(0, queue.Index);
        Assert.Equal((ushort)1, queue.Verse);

        queue.Slide(1);
        await Until(() => voice.Spoken.Count == 4);
        Assert.Equal("text 2", voice.Spoken[3]);
        Assert.Equal((ushort)2, queue.Verse);
    }

    [Fact]
    public async Task A_start_still_preparing_is_dropped_by_a_cancel_and_releases_its_voice()
    {
        var voice = new FakeVoice { PrepareGate = new TaskCompletionSource<bool>() };
        using var queue = new TtsQueue();
        var run = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));
        await Until(() => voice.PreparedRate == 100);

        queue.CancelPending();
        voice.PrepareGate.TrySetResult(true);
        await run;

        Assert.Empty(voice.Spoken);
        Assert.False(queue.Playing);
        Assert.Null(queue.Verse);
        Assert.True(voice.Disposed);
    }

    [Fact]
    public async Task A_cancel_that_lands_while_the_previous_voice_is_disposed_wins()
    {
        // Review r2 N1: the epoch check after PrepareAsync used to be undone by SpeakFromAsync
        // bumping the epoch again, so a chapter switch exactly while the previous voice was
        // being released still started the old chapter. The start's own epoch is the guard now.
        var first = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(first, "ru-RU", 1.0, Lines(1));
        await Until(() => first.Spoken.Count == 1);
        queue.Stop();
        first.OnDispose = queue.CancelPending;

        var second = new FakeVoice();
        await queue.StartAsync(second, "ru-RU", 1.0, Lines(1));
        await Task.Delay(60);

        Assert.True(first.Disposed);
        Assert.Empty(second.Spoken);
        Assert.False(queue.Playing);
        Assert.Null(queue.Verse);
        Assert.Equal(TtsNotice.None, queue.Notice);
    }

    [Fact]
    public async Task A_failed_prepare_disposes_the_previous_voice()
    {
        var first = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(first, "ru-RU", 1.0, Lines(1));
        await Until(() => first.Spoken.Count == 1);
        Assert.False(first.Disposed);

        var second = new FakeVoice { Ready = false };
        await queue.StartAsync(second, "ru-RU", 1.0, Lines(1, 2));

        Assert.True(first.Disposed);
        Assert.True(first.Stops >= 1);
        Assert.Equal(TtsNotice.NoEngine, queue.Notice);
        Assert.False(queue.Playing);
    }

    [Fact]
    public async Task Stop_clears_the_queue_and_the_media_session()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        _ = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));
        await Until(() => voice.Spoken.Count == 1);
        bool cleared = false;
        queue.MediaCleared += () => cleared = true;

        queue.Stop();

        Assert.True(cleared);
        Assert.False(queue.Playing);
        Assert.False(queue.Paused);
        Assert.Null(queue.Verse);
        Assert.True(voice.Stops >= 1);
    }

    [Fact]
    public async Task A_rejected_verse_is_retried_once_then_reported()
    {
        var voice = new FakeVoice { AutoFinish = true };
        voice.Outcomes = new Queue<bool>(new[] { false, false });
        using var queue = new TtsQueue();

        await queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));

        Assert.Equal(new[] { "text 1", "text 1" }, voice.Spoken);
        Assert.Equal(TtsNotice.Rejected, queue.Notice);
        Assert.False(queue.Playing);
        Assert.Null(queue.Verse);
    }

    [Fact]
    public async Task A_rejected_first_attempt_that_succeeds_on_retry_keeps_reading()
    {
        var voice = new FakeVoice();
        using var queue = new TtsQueue();
        var run = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1, 2));
        await Until(() => voice.Spoken.Count == 1);
        voice.Finish(false);
        await Until(() => voice.Spoken.Count == 2);
        Assert.Equal("text 1", voice.Spoken[1]);
        voice.Finish(true);
        await Until(() => voice.Spoken.Count == 3);
        Assert.Equal("text 2", voice.Spoken[2]);
        voice.Finish(true);
        await run;
        Assert.Equal(TtsNotice.None, queue.Notice);
        Assert.False(queue.Playing);
    }

    [Fact]
    public async Task Dispose_releases_the_voice()
    {
        var voice = new FakeVoice();
        var queue = new TtsQueue();
        _ = queue.StartAsync(voice, "ru-RU", 1.0, Lines(1));
        await Until(() => voice.Spoken.Count == 1);

        queue.Dispose();

        Assert.True(voice.Disposed);
    }
}
