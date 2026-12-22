using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Read-aloud controller of the shell (Stage 4 M5): the port of ReaderTtsService's screen
/// side — it turns the open chapter into a queue, drives the player state the bar reads and
/// mirrors the position to the platform media session. Driven with a fake platform, so the
/// start pill, the pause / resume / step transitions, the missing-engine notice and the
/// media session updates are proven without a device synthesizer.
/// </summary>
public class TtsReadAloudTests
{
    private sealed class FakeVoice : ITtsVoice
    {
        private TaskCompletionSource<bool>? _pending;

        public bool Ready { get; set; } = true;

        /// <summary>When set, PrepareAsync waits for it: the test can act while a start prepares.</summary>
        public TaskCompletionSource<bool>? PrepareGate { get; set; }

        public List<string> Spoken { get; } = new();

        public string Language { get; private set; } = string.Empty;

        public int Rate { get; private set; } = -1;

        public async Task<bool> PrepareAsync(string language, double rate)
        {
            Language = language;
            Rate = (int)Math.Round(rate * 100);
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
            return tcs.Task;
        }

        public void Finish() => _pending?.TrySetResult(true);

        public void Stop() => _pending?.TrySetResult(false);

        /// <summary>Runs inside Dispose: lets a test land a chapter switch in that window.</summary>
        public Action? OnDispose { get; set; }

        public bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
            OnDispose?.Invoke();
        }
    }

    private sealed class FakePlatform : ITtsPlatform
    {
        public FakeVoice Voice { get; } = new();

        public List<(string Title, int Index, int Total, ushort? Verse, bool Playing)> Media { get; } = new();

        public int Cleared { get; private set; }

        public bool PermissionAsked { get; private set; }

        public Action? OnPause;
        public Action? OnResume;
        public Action? OnPrev;
        public Action? OnNext;
        public Action? OnStop;

        /// <summary>When set, every start gets a fresh voice from the factory.</summary>
        public Func<ITtsVoice>? Factory { get; set; }

        public ITtsVoice CreateVoice() => Factory is null ? Voice : Factory();

        public void EnsurePermission() => PermissionAsked = true;

        public void SetCallbacks(Action? onPause, Action? onResume, Action? onPrev, Action? onNext, Action? onStop)
        {
            OnPause = onPause;
            OnResume = onResume;
            OnPrev = onPrev;
            OnNext = onNext;
            OnStop = onStop;
        }

        public void UpdateMedia(string title, int index, int total, ushort? verse, bool playing) =>
            Media.Add((title, index, total, verse, playing));

        public void ClearMedia() => Cleared++;
    }

    private static Chapter Sample() => new()
    {
        Number = 1,
        Blocks =
        {
            new Block
            {
                Marker = "p",
                Spans =
                {
                    new Span.Verse(1),
                    new Span.Text("Первый стих", string.Empty, string.Empty),
                    new Span.Verse(2),
                    new Span.Text("Второй стих", string.Empty, string.Empty),
                    new Span.Verse(3),
                    new Span.Text("Третий стих", string.Empty, string.Empty),
                },
            },
        },
    };

    private static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(5);
        }
        Assert.True(condition(), "condition was not reached in time");
    }

    [Fact]
    public async Task Reading_a_chapter_updates_the_player_and_the_media_session()
    {
        var platform = new FakePlatform();
        ITtsPlatform saved = TtsHost.Platform;
        TtsHost.Platform = platform;
        try
        {
            using var tts = new TtsReadAloud();
            tts.SetChapter("GEN", 1, "russyn", "Бытие 1", "en", Sample());
            Assert.False(tts.View.Value.Active);
            Assert.False(tts.View.Value.HasNotice);

            tts.Toggle();
            await Until(() => platform.Media.Count == 1);

            TtsView view = tts.View.Value;
            Assert.True(view.Active);
            Assert.False(view.Paused);
            Assert.Equal(0, view.Index);
            Assert.Equal((ushort)1, view.Verse);
            Assert.Equal(3, view.Total);
            Assert.Equal("system", view.BackendId);
            Assert.Equal("en-US", platform.Voice.Language);
            Assert.Equal(100, platform.Voice.Rate);
            Assert.True(platform.PermissionAsked);
            Assert.Equal(("Бытие 1", 0, 3, (ushort?)1, true), platform.Media[0]);

            tts.Pause();
            Assert.True(tts.View.Value.Paused);
            Assert.Equal(("Бытие 1", 0, 3, (ushort?)1, false), platform.Media[^1]);

            // Resume repeats the verse; the next verse follows when the phrase ends.
            platform.OnResume!();
            await Until(() => platform.Voice.Spoken.Count == 2);
            Assert.Equal("Первый стих", platform.Voice.Spoken[1]);
            Assert.False(tts.View.Value.Paused);
            platform.Voice.Finish();
            await Until(() => platform.Voice.Spoken.Count == 3);
            Assert.Equal("Второй стих", platform.Voice.Spoken[2]);
            Assert.Equal((ushort)2, tts.View.Value.Verse);
            platform.Voice.Finish();
            await Until(() => platform.Voice.Spoken.Count == 4);
            platform.Voice.Finish();
            await Until(() => !tts.View.Value.Active);
            Assert.True(platform.Cleared >= 1);
        }
        finally
        {
            TtsHost.Platform = saved;
        }
    }

    [Fact]
    public async Task Switching_the_chapter_while_the_voice_prepares_never_speaks_the_old_chapter()
    {
        var platform = new FakePlatform();
        platform.Voice.PrepareGate = new TaskCompletionSource<bool>();
        ITtsPlatform saved = TtsHost.Platform;
        TtsHost.Platform = platform;
        try
        {
            using var tts = new TtsReadAloud();
            tts.SetChapter("GEN", 1, "russyn", "Бытие 1", "ru", Sample());
            tts.Toggle();
            await Until(() => platform.Voice.Rate == 100);

            // The reader moves to another chapter before the engine came up (GEN → EXO).
            tts.SetChapter("EXO", 1, "russyn", "Исход 1", "ru", Sample());
            platform.Voice.PrepareGate.TrySetResult(true);
            await Task.Delay(120);

            Assert.Empty(platform.Voice.Spoken);
            Assert.False(tts.View.Value.Active);
            Assert.False(tts.View.Value.HasNotice);
            Assert.Empty(platform.Media);
        }
        finally
        {
            TtsHost.Platform = saved;
        }
    }

    [Fact]
    public async Task A_chapter_switch_while_the_previous_voice_is_disposed_never_speaks_the_old_chapter()
    {
        // Review r2 N1: the queue switch lands exactly inside Dispose of the previous voice.
        var platform = new FakePlatform();
        var second = new FakeVoice();
        int created = 0;
        platform.Factory = () => created++ == 0 ? platform.Voice : second;
        ITtsPlatform saved = TtsHost.Platform;
        TtsHost.Platform = platform;
        try
        {
            using var tts = new TtsReadAloud();
            tts.SetChapter("GEN", 1, "russyn", "Бытие 1", "ru", Sample());
            tts.Toggle();
            await Until(() => platform.Voice.Spoken.Count == 1);

            var third = new Chapter
            {
                Number = 2,
                Blocks =
                {
                    new Block
                    {
                        Marker = "p",
                        Spans =
                        {
                            new Span.Verse(1),
                            new Span.Text("Новая глава", string.Empty, string.Empty),
                        },
                    },
                },
            };
            var fourth = new Chapter
            {
                Number = 3,
                Blocks =
                {
                    new Block
                    {
                        Marker = "p",
                        Spans =
                        {
                            new Span.Verse(1),
                            new Span.Text("Третья глава", string.Empty, string.Empty),
                        },
                    },
                },
            };
            platform.Voice.OnDispose = () => tts.SetChapter("GEN", 3, "russyn", "Бытие 3", "ru", fourth);
            tts.SetChapter("GEN", 2, "russyn", "Бытие 2", "ru", third);
            tts.Toggle();
            await Task.Delay(120);

            Assert.True(platform.Voice.Disposed);
            Assert.Empty(second.Spoken);
            Assert.False(tts.View.Value.Active);
            Assert.False(tts.View.Value.HasNotice);
        }
        finally
        {
            TtsHost.Platform = saved;
        }
    }

    [Fact]
    public async Task A_platform_without_an_engine_shows_the_notice_instead_of_playing()
    {
        var platform = new FakePlatform();
        platform.Voice.Ready = false;
        ITtsPlatform saved = TtsHost.Platform;
        TtsHost.Platform = platform;
        try
        {
            using var tts = new TtsReadAloud();
            tts.SetChapter("GEN", 1, "russyn", "Бытие 1", "ru", Sample());

            tts.Toggle();
            await Until(() => tts.View.Value.HasNotice);

            Assert.Equal(TtsNotice.NoEngine, tts.View.Value.Notice);
            Assert.False(tts.View.Value.Active);
            Assert.Empty(platform.Voice.Spoken);

            tts.DismissNotice();
            Assert.False(tts.View.Value.HasNotice);
        }
        finally
        {
            TtsHost.Platform = saved;
        }
    }

    [Fact]
    public async Task Media_buttons_forward_to_the_queue_and_a_chapter_switch_stops_it()
    {
        var platform = new FakePlatform();
        ITtsPlatform saved = TtsHost.Platform;
        TtsHost.Platform = platform;
        try
        {
            using var tts = new TtsReadAloud();
            tts.SetChapter("GEN", 1, "russyn", "Бытие 1", "ru", Sample());
            tts.Toggle();
            await Until(() => platform.Media.Count == 1);

            platform.OnNext!();
            await Until(() => platform.Voice.Spoken.Count == 2);
            Assert.Equal("Второй стих", platform.Voice.Spoken[1]);
            Assert.Equal((ushort)2, tts.View.Value.Verse);

            platform.OnPause!();
            Assert.True(tts.View.Value.Paused);
            platform.OnPrev!();
            Assert.Equal((ushort)1, tts.View.Value.Verse);

            tts.SetChapter("EXO", 1, "russyn", "Исход 1", "ru", Sample());
            Assert.False(tts.View.Value.Active);
            Assert.False(tts.View.Value.Paused);
        }
        finally
        {
            TtsHost.Platform = saved;
        }
    }

    [Fact]
    public async Task The_stored_rate_reaches_the_voice_and_the_accented_voice_text_is_spoken()
    {
        var platform = new FakePlatform();
        ITtsPlatform saved = TtsHost.Platform;
        Func<(string Engine, double Rate)> savedPreferences = TtsHost.Preferences;
        TtsHost.Platform = platform;
        TtsHost.Preferences = static () => (ReaderSettings.VoiceEngineSystem, 1.4);
        TtsHost.Accentor = static () => DictAccentor.Builtin;
        TtsHost.Dictionary = static () => PronounceDict.Base;
        try
        {
            var chapter = new Chapter
            {
                Number = 1,
                Blocks =
                {
                    new Block
                    {
                        Marker = "p",
                        Spans =
                        {
                            new Span.Verse(1),
                            new Span.Text("Иисус и Давид", string.Empty, string.Empty),
                        },
                    },
                },
            };
            using var tts = new TtsReadAloud();
            tts.SetChapter("GEN", 1, "russyn", "Бытие 1", "ru", chapter);

            tts.Toggle();
            await Until(() => platform.Media.Count == 1);

            Assert.Equal(140, platform.Voice.Rate);
            Assert.Equal("ru-RU", platform.Voice.Language);
            Assert.Equal("Иису́с и Дави́д", Assert.Single(platform.Voice.Spoken));
        }
        finally
        {
            TtsHost.Platform = saved;
            TtsHost.Preferences = savedPreferences;
            TtsHost.Accentor = static () => null;
            TtsHost.Dictionary = static () => null;
        }
    }
}
