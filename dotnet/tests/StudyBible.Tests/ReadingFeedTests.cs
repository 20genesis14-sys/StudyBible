using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Reading screen of Stage 3 M4: the verse feed built from a chapter's reading layer (heading
/// row, verse rows, superscription and excluded notes/headings), the swipe commit thresholds,
/// and the reader-state chapter navigation over real module data — a chapter of the longest
/// psalm loads through the navigation loader, a second navigation supersedes the first, the
/// loader is rebuilt after a translation switch, and a saved verse survives a restart.
/// </summary>
public class ReadingFeedTests
{
    private static (string DataDir, string UserDataPath) NewDataRoot(params string[] modules)
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        foreach (var module in modules)
        {
            AwAuiTestData.LinkModule(modulesDir, module);
        }
        return (dataDir, Path.Combine(dataDir, "userdata.db"));
    }

    private static Chapter SampleChapter() => new()
    {
        Number = 152,
        Blocks =
        {
            new Block
            {
                Marker = "d",
                Spans = { new Span.Text("Title of the psalm", string.Empty, string.Empty) },
            },
            new Block
            {
                Marker = "p",
                Spans =
                {
                    new Span.Verse(1),
                    new Span.Text("First", string.Empty, string.Empty),
                    new Span.Note('f', "a", "footnote body", string.Empty),
                    new Span.Text("verse", string.Empty, string.Empty),
                },
            },
            new Block
            {
                Marker = "s1",
                Spans = { new Span.Text("Section heading", string.Empty, string.Empty) },
            },
            new Block
            {
                Marker = "q1",
                Spans = { new Span.Verse(2), new Span.Text("Second", string.Empty, string.Empty) },
            },
        },
    };

    [Fact]
    public void Feed_is_the_chapter_heading_followed_by_the_verse_texts()
    {
        var chapter = SampleChapter();
        var rows = ChapterReadingFeed.Build(chapter);

        Assert.Equal(ReadingRowKind.ChapterHeading, rows[0].Kind);
        Assert.Equal(-1, ChapterReadingFeed.KeyOf(rows[0]));
        Assert.Equal(ReadingRowKind.Verse, rows[1].Kind);
        Assert.Equal(0, rows[1].Verse);
        Assert.Equal("Title of the psalm", rows[1].Text);
        Assert.Equal(1, rows[2].Verse);
        Assert.Equal("First verse", rows[2].Text);
        Assert.Equal(2, rows[3].Verse);
        Assert.Equal("Second", rows[3].Text);
        Assert.Equal(4, rows.Count);
        Assert.Equal(1, ChapterReadingFeed.KeyOf(rows[2]));
        Assert.Equal(2, ChapterReadingFeed.KeyOf(rows[3]));

        // The feed is exactly the heading plus what Chapter.VerseTexts yields: notes and
        // section headings never reach the reading rows.
        var expected = chapter.VerseTexts();
        Assert.Equal(expected.Count, rows.Count - 1);
        for (int i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Number, rows[i + 1].Verse);
            Assert.Equal(expected[i].Text, rows[i + 1].Text);
        }
    }

    [Fact]
    public void Feed_estimated_height_is_the_virtualizer_constant()
    {
        Assert.Equal(140, ChapterReadingFeed.EstimatedRowHeight);
        Assert.Equal(26, ChapterSwipe.StartDistance);
    }

    [Fact]
    public void Feed_rejects_a_null_chapter()
    {
        Assert.Throws<ArgumentNullException>(() => ChapterReadingFeed.Build(null!));
    }

    [Theory]
    [InlineData(120, 0, 400, true, true, 1)]
    [InlineData(-120, 82476, 400, true, true, -1)]
    [InlineData(101, 0, 400, true, true, 1)]
    [InlineData(-101, 0, 400, true, true, -1)]
    [InlineData(100, 0, 400, true, true, 0)]
    [InlineData(-100, 0, 400, true, true, 0)]
    [InlineData(50, 401, 400, true, true, 1)]
    [InlineData(-50, -401, 400, true, true, -1)]
    [InlineData(50, 400, 400, true, true, 0)]
    [InlineData(50, -900, 400, true, true, 0)]
    [InlineData(-50, 900, 400, true, true, 0)]
    [InlineData(200, 0, 400, false, true, 0)]
    [InlineData(-200, 0, 400, true, false, 0)]
    [InlineData(200, 900, 400, false, true, 0)]
    [InlineData(0, 900, 400, true, true, 0)]
    [InlineData(500, 900, 0, true, true, 0)]
    public void Swipe_decision_commits_by_distance_or_flick_in_the_drag_direction(
        double totalX, double velocityX, double width, bool hasPrevious, bool hasNext, int expected)
    {
        Assert.Equal(expected, ChapterSwipe.Decide(totalX, velocityX, width, hasPrevious, hasNext));
    }

    [Fact]
    public void Swipe_ignores_non_finite_samples()
    {
        Assert.Equal(0, ChapterSwipe.Decide(double.NaN, 0, 400, true, true));
        Assert.Equal(0, ChapterSwipe.Decide(200, double.NaN, 400, true, true));
    }

    [Fact]
    public async Task Longest_psalm_loads_through_the_reader_navigation_loader()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var loader = state.NavigationLoader;
        Assert.Same(loader, state.NavigationLoader);

        var reference = new ChapterRef("PSA", 118);
        await loader.NavigateAsync(reference);

        Assert.Equal(1, loader.Started);
        Assert.Equal(1, loader.Completed);
        Assert.Equal(0, loader.Cancelled);
        var data = Assert.IsType<ChapterData>(loader.Data);
        var chapter = ReaderShellState.ChapterOf(data);
        Assert.NotNull(chapter);
        var rows = ChapterReadingFeed.Build(chapter!);
        var texts = chapter!.VerseTexts();
        Assert.True(texts.Count > 150, "Psalm 118 has 176 verses; realised " + texts.Count);
        Assert.Equal(texts.Count + 1, rows.Count);
        Assert.Equal(ReadingRowKind.ChapterHeading, rows[0].Kind);
        Assert.All(rows.Skip(1), row => Assert.False(string.IsNullOrEmpty(row.Text)));
        Assert.Contains(texts, verse => verse.Text.Contains("Блаженны", StringComparison.Ordinal));
        Assert.Equal(reference, data.Chapter);
    }

    [Fact]
    public async Task A_second_navigation_supersedes_the_first_without_stale_data()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var loader = state.NavigationLoader;

        var first = loader.NavigateAsync(new ChapterRef("PSA", 118));
        var second = loader.NavigateAsync(new ChapterRef("PSA", 119));
        await Task.WhenAll(first, second);

        Assert.Equal(2, loader.Started);
        Assert.Equal(2, loader.Completed + loader.Cancelled + loader.Discarded);
        var data = Assert.IsType<ChapterData>(loader.Data);
        Assert.Equal("PSA", data.Chapter.Book);
        Assert.Equal(119, data.Chapter.Chapter);
        var chapter = ReaderShellState.ChapterOf(data);
        Assert.NotNull(chapter);
        Assert.NotEmpty(ChapterReadingFeed.Build(chapter!));
    }

    [Fact]
    public async Task Translation_switch_rebuilds_the_loader_over_the_new_module()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb", "engbsb.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var russian = state.NavigationLoader;
        state.OpenChapter("PSA", 118);
        await russian.NavigateAsync(new ChapterRef("PSA", 118));
        var russianChapter = ReaderShellState.ChapterOf(Assert.IsType<ChapterData>(russian.Data))!;
        var russianRows = ChapterReadingFeed.Build(russianChapter);

        Assert.Equal("engbsb", state.SelectTranslation("engbsb").Module);
        var english = state.NavigationLoader;
        Assert.NotSame(russian, english);
        await english.NavigateAsync(new ChapterRef("PSA", 118));
        var englishChapter = ReaderShellState.ChapterOf(Assert.IsType<ChapterData>(english.Data))!;
        var englishRows = ChapterReadingFeed.Build(englishChapter);

        // The two translations number this psalm differently (the Synodal follows the
        // Septuagint), so the row counts differ; both feeds carry real verse texts.
        Assert.True(russianRows.Count > 150, "Russian Psalm 118 rows: " + russianRows.Count);
        Assert.True(englishRows.Count > 10, "English Psalm 118 rows: " + englishRows.Count);
        Assert.NotEqual(russianRows[1].Text, englishRows[1].Text);
        Assert.Contains(russianRows, row => row.Text.Contains("Блаженны", StringComparison.Ordinal));
        Assert.Contains(englishRows, row => row.Text.Contains("LORD", StringComparison.Ordinal));
        Assert.Equal(new ChapterRef("PSA", 118), english.Data!.Chapter);
    }

    [Fact]
    public void Saved_verse_survives_a_restart_and_keeps_the_chapter()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb");
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            var state = new ReaderShellState(services);
            Assert.Equal(new ReadingPosition("russyn", "PSA", 118, 1), state.OpenChapter("PSA", 118));
            Assert.Equal(new ReadingPosition("russyn", "PSA", 118, 51), state.SaveVerse(51));
            // Verse 0 (the superscription row) never becomes the stored verse.
            Assert.Equal(1, state.SaveVerse(0).Verse);
            Assert.Equal(51, state.SaveVerse(51).Verse);
        }
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            var state = new ReaderShellState(restarted);
            Assert.Equal(new ReadingPosition("russyn", "PSA", 118, 51), state.Position);
            // The Continue card resumes the stored verse instead of clamping it to verse 1.
            Assert.Equal(51, state.OpenChapter(state.Position.Book, state.Position.Chapter, state.Position.Verse).Verse);
        }
    }

    [Fact]
    public void Chapter_of_a_batch_without_the_chapter_need_is_null()
    {
        var empty = new ChapterData(new ChapterRef("GEN", 1),
            new Dictionary<string, IReadOnlyDictionary<string, object?>>(), 0);
        Assert.Null(ReaderShellState.ChapterOf(empty));

        var wrongLayer = new ChapterData(new ChapterRef("GEN", 1),
            new Dictionary<string, IReadOnlyDictionary<string, object?>>
            {
                [LayerIds.Xrefs] = new Dictionary<string, object?> { [ChapterLayer.NeedChapter] = new Chapter() },
            }, 1);
        Assert.Null(ReaderShellState.ChapterOf(wrongLayer));

        var chapter = new Chapter { Number = 1 };
        var right = new ChapterData(new ChapterRef("GEN", 1),
            new Dictionary<string, IReadOnlyDictionary<string, object?>>
            {
                [LayerIds.Chapter] = new Dictionary<string, object?> { [ChapterLayer.NeedChapter] = chapter },
            }, 1);
        Assert.Same(chapter, ReaderShellState.ChapterOf(right));
    }

    [Fact]
    public async Task Loaded_chapter_batch_is_reused_instead_of_read_again()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var first = new ChapterRef("PSA", 118);
        await state.NavigateToAsync(first);
        var loader = state.NavigationLoader;
        Assert.Equal(1, loader.Started);
        Assert.Equal(1, loader.Completed);
        Assert.NotNull(state.LoadedChapter(first));

        await state.NavigateToAsync(first);
        Assert.Equal(1, loader.Started);
        Assert.Equal(1, loader.Completed);

        var second = new ChapterRef("PSA", 119);
        await state.NavigateToAsync(second);
        Assert.Equal(2, loader.Started);
        Assert.NotNull(state.LoadedChapter(second));
        Assert.Null(state.LoadedChapter(first));
    }

    [Fact]
    public async Task A_preload_in_flight_is_awaited_instead_of_started_twice()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var reference = new ChapterRef("PSA", 118);
        var preload = state.NavigateToAsync(reference);
        var screen = state.NavigateToAsync(reference);
        await Task.WhenAll(preload, screen);
        var loader = state.NavigationLoader;
        Assert.Equal(1, loader.Started);
        Assert.Equal(1, loader.Completed);
        Assert.NotNull(state.LoadedChapter(reference));
    }

    [Theory]
    [InlineData(-100, 100, false)]
    [InlineData(-100, 50, true)]
    [InlineData(100, -66, true)]
    [InlineData(100, 67, false)]
    [InlineData(26, 0, false)]
    [InlineData(27, 0, true)]
    [InlineData(-26.5, -1, true)]
    [InlineData(20, 5, false)]
    [InlineData(0, 100, false)]
    [InlineData(100, 66, true)]
    [InlineData(double.NaN, 0, false)]
    [InlineData(100, double.NaN, false)]
    [InlineData(double.PositiveInfinity, 0, false)]
    public void Swipe_start_zone_requires_horizontal_travel_dominating_the_vertical(
        double totalX, double totalY, bool expected)
    {
        Assert.Equal(expected, ChapterSwipe.CanStart(totalX, totalY));
    }

    [Fact]
    public void Diagonal_drag_never_engages_the_swipe()
    {
        var swipe = new ChapterSwipeSession();
        swipe.Started();
        // A 1:1 diagonal passes the X-axis recognizer but not the 1.5 start zone.
        Assert.False(swipe.Changed(-30, 30));
        Assert.False(swipe.Changed(-100, 100));
        Assert.False(swipe.Engaged);
        Assert.Equal(0, swipe.Offset);
        // Releasing it resets at once: nothing is visible, no transition is awaited.
        Assert.False(swipe.Ended(-100, 500, 400, true, true));
        Assert.False(swipe.Animating);
        Assert.Equal(0, swipe.Commit);
        Assert.Equal(0, swipe.Offset);
        Assert.Equal(0, swipe.TransitionEnded());
    }

    [Fact]
    public void Engaged_swipe_follows_the_finger_commits_and_resets_on_transition_end()
    {
        var swipe = new ChapterSwipeSession();
        swipe.Started();
        Assert.True(swipe.Changed(-150, 50));
        Assert.True(swipe.Engaged);
        Assert.Equal(-150, swipe.Offset);

        Assert.True(swipe.Ended(-150, 0, 400, true, true));
        Assert.True(swipe.Animating);
        Assert.Equal(-1, swipe.Commit);
        Assert.Equal(-400, swipe.Offset);
        // Samples arriving while a transition is armed do not move the panel.
        Assert.False(swipe.Changed(-50, 0));

        Assert.Equal(-1, swipe.TransitionEnded());
        Assert.False(swipe.Animating);
        Assert.Equal(0, swipe.Commit);
        Assert.Equal(0, swipe.Offset);
        Assert.Equal(0, swipe.TransitionEnded());
    }

    [Fact]
    public void Release_inside_the_commit_threshold_snaps_back_or_resets_without_transition()
    {
        // Visible drag that does not commit: a transition must run back to zero.
        var dragged = new ChapterSwipeSession();
        dragged.Started();
        Assert.True(dragged.Changed(-100, 0));
        Assert.True(dragged.Ended(-100, 0, 400, true, true));
        Assert.True(dragged.Animating);
        Assert.Equal(0, dragged.Commit);
        Assert.Equal(0, dragged.Offset);
        Assert.Equal(0, dragged.TransitionEnded());

        // Raw pointer cancellation resets at once when nothing was moved on screen, so the
        // screen never waits for a transitionend that cannot arrive.
        var cancelledAtStart = new ChapterSwipeSession();
        cancelledAtStart.Started();
        Assert.False(cancelledAtStart.Cancelled());
        Assert.False(cancelledAtStart.Animating);
        Assert.Equal(0, cancelledAtStart.Commit);
        Assert.Equal(0, cancelledAtStart.Offset);

        // Cancelling a visible drag animates back to zero.
        var cancelledMidway = new ChapterSwipeSession();
        cancelledMidway.Started();
        Assert.True(cancelledMidway.Changed(-80, 0));
        Assert.True(cancelledMidway.Cancelled());
        Assert.True(cancelledMidway.Animating);
        Assert.Equal(0, cancelledMidway.Offset);

        // A drag that came back to a sub-pixel offset and released below the threshold has
        // nothing visible to animate: the state resets instead of arming a transition.
        var tiny = new ChapterSwipeSession();
        tiny.Started();
        Assert.True(tiny.Changed(-30, 0));
        Assert.True(tiny.Changed(-0.4, 0));
        Assert.False(tiny.Ended(-0.4, 0, 400, true, true));
        Assert.False(tiny.Animating);
        Assert.Equal(0, tiny.Commit);
        Assert.Equal(0, tiny.Offset);
    }

    [Fact]
    public void Swipe_at_a_book_edge_commits_nothing_and_snaps_back()
    {
        var first = new ChapterSwipeSession();
        first.Started();
        Assert.True(first.Changed(200, 0));
        Assert.True(first.Ended(200, 0, 400, hasPrevious: false, hasNext: true));
        Assert.True(first.Animating);
        Assert.Equal(0, first.Commit);
        Assert.Equal(0, first.Offset);

        var last = new ChapterSwipeSession();
        last.Started();
        Assert.True(last.Changed(-200, 0));
        Assert.True(last.Ended(-200, 0, 400, hasPrevious: true, hasNext: false));
        Assert.True(last.Animating);
        Assert.Equal(0, last.Commit);
        Assert.Equal(0, last.Offset);
    }
}
