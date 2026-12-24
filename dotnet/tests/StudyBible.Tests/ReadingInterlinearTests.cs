// The reading-screen integration of the interlinear (Stage 3 M6 integration): the feed the
// screen keeps (opened only with the Chapter of that chapter and translation, reopened on a
// change of chapter, translation or originals module, retuned for a width change, a failed
// open tried once), the layout and surface geometry at both feed widths, the word a tap lands
// on, the word card data, and the screen contracts the AppHost cannot be referenced for.
//
// ReadingInterlinear.cs is compiled into this assembly (see the csproj), so the feed policy
// runs against the real modules and real chapters; the screen file itself is a NativeAOT
// executable and its wiring is checked against the sources, as SelectionPanGateTests does.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwAUI;
using AwAUI.UI;
using Div = StudyBible.AppHost.Div;
using StudyBible.App.Interlinear;
using StudyBible.AppHost;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class ReadingInterlinearTests
{
    private const float WideWidth = 720f;
    private const float NarrowWidth = 328f;

    private readonly ITestOutputHelper _output;

    public ReadingInterlinearTests(ITestOutputHelper output) => _output = output;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root not found above " + AppContext.BaseDirectory);
    }

    private static string Slice(string text, string from, string to)
    {
        int start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, "source anchor missing: " + from);
        int end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        Assert.True(end > start, "source anchor missing: " + to);
        return text.Substring(start, end - start);
    }

    private static string Screen() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));

    private static ModuleReader OpenModule(string name) =>
        ModuleReader.Open(AwAuiTestData.Require(AwAuiTestData.ModuleFile(name), "module " + name));

    private static AwAuiTextShaper Shaper()
    {
        var shaper = new AwAuiTextShaper();
        shaper.AddFont(0, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        shaper.AddFont(1, TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        shaper.AddFont(2, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        return shaper;
    }

    private static InterlinearLayoutOptions Options(float width) => new(
        width, TranslationSize: 17f, InterlinearSize: 13f, VerseNumSize: 11f,
        SpaceWidth: 5f, TierGap: 2f, LineGap: 8f,
        TranslationFont: 0, HebrewFont: 1, GreekFont: 2);

    /// <summary>Data folder of the real modules named: the originals and the translations.</summary>
    private static string DataFolder(params string[] modules)
    {
        string dir = AwAuiTestData.NewTempDir();
        string folder = Path.Combine(dir, "modules");
        foreach (string module in modules)
        {
            AwAuiTestData.LinkModule(folder, module);
        }
        return dir;
    }

    private static AppServices Services(string dataDirectory, string readingModule)
    {
        var services = AppServices.Create(
            dataDirectory: dataDirectory, userDataPath: AwAuiTestData.NewTempUserData(),
            readingModuleId: readingModule);
        // the app host registers its embedded faces on the shared shaper from its own assembly;
        // here the test assembly carries the faces, so they are registered by hand (same ids)
        if (services.Shaper is AwAuiTextShaper shaper)
        {
            shaper.AddFont(0, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
            shaper.AddFont(1, TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
            shaper.AddFont(2, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        }
        return services;
    }

    private static Chapter LoadChapter(AppServices services, string book, int chapter) =>
        LoadChapterOf(services.ReadingModuleId + ".sb", book, chapter);

    private static Chapter LoadChapterOf(string moduleFile, string book, int chapter)
    {
        using var reader = ModuleReader.Open(AwAuiTestData.Require(
            AwAuiTestData.ModuleFile(moduleFile), "module " + moduleFile));
        return reader.ReadChapter(book, checked((ushort)chapter))
            ?? throw new Xunit.Sdk.XunitException("chapter " + book + " " + chapter + " in " + moduleFile);
    }

    // ------------------------------------------------------------ feed of the mounted screen

    [Fact]
    public void The_feed_is_never_opened_without_the_chapter_of_that_chapter_and_translation()
    {
        // the reading screen rebuilds when the route points at another chapter, before the
        // chapter itself is loaded: with no Chapter of that key there must be no feed at all,
        // never one carrying the text of the chapter before it
        string data = DataFolder("oshb.sb", "engbsb.sb");
        using var services = Services(data, "engbsb");
        using var feeds = new ReadingInterlinearFeeds();
        var options = Options(WideWidth);
        var style = new InterlinearStyle();
        string moduleId = services.InterlinearModuleId!;
        Assert.Equal("oshb", moduleId);

        Assert.Null(feeds.Sync(services, moduleId, "engbsb", "PSA", 119, null, string.Empty, options, style, null));
        Assert.Equal(0, feeds.Opens);
        Assert.Equal(string.Empty, feeds.Fault);

        // the loaded chapter of PSA 119 is not the data of PSA 120
        var chapter119 = LoadChapter(services, "PSA", 119);
        string key119 = ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 119);
        Assert.Null(feeds.Sync(services, moduleId, "engbsb", "PSA", 120, chapter119, key119, options, style, null));
        Assert.Equal(0, feeds.Opens);
        Assert.Null(feeds.Source);

        // the matching chapter opens the feed, and it says the words of that chapter
        var source = feeds.Sync(services, moduleId, "engbsb", "PSA", 119, chapter119, key119, options, style, null);
        Assert.NotNull(source);
        Assert.Equal(1, feeds.Opens);
        Assert.StartsWith("Blessed", source!.Translation(1), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, source.VerseListReads);
        // the screen read the verse it laid out, not the chapter: one window of 16 verses
        Assert.Equal(1, source.VerseReads);
    }

    [Fact]
    public void A_chapter_change_reopens_the_feed_with_the_new_translation_line()
    {
        // the regression the review found: scrolling to the next chapter on a mounted screen
        // left the translation line of the chapter before it
        string data = DataFolder("oshb.sb", "engbsb.sb");
        using var services = Services(data, "engbsb");
        using var feeds = new ReadingInterlinearFeeds();
        var options = Options(WideWidth);
        var style = new InterlinearStyle();
        string moduleId = services.InterlinearModuleId!;

        var chapter119 = LoadChapter(services, "PSA", 119);
        string key119 = ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 119);
        var first = feeds.Sync(services, moduleId, "engbsb", "PSA", 119, chapter119, key119, options, style, null);
        Assert.NotNull(first);
        string line119 = first!.Translation(1);
        Assert.Equal(line119, first.Translation(1));
        Assert.NotEqual(first.Translation(1), first.Translation(2));

        // the route moves to PSA 120 while the chapter is still loading: the old feed goes
        var chapter120 = LoadChapter(services, "PSA", 120);
        string key120 = ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 120);
        Assert.Null(feeds.Sync(services, moduleId, "engbsb", "PSA", 120, chapter119, key119, options, style, null));
        Assert.Null(feeds.Source);

        // the new chapter arrives: a new feed, and its verse 1 is the text of Psalm 120
        var second = feeds.Sync(services, moduleId, "engbsb", "PSA", 120, chapter120, key120, options, style, null);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Equal(2, feeds.Opens);
        string line120 = second!.Translation(1);
        Assert.NotEqual(line119, line120);
        Assert.Equal(1, second.VerseListReads);

        // and the laid out verse carries that line, not the previous one
        var layout = second.Layout(1);
        Assert.NotNull(layout);
        var translation = string.Concat(layout!.Boxes.Where(b => b.Tier == Tier.Translation).Select(b => b.Text + " "));
        Assert.Contains(ReadingInterlinearTestsLexicon.FirstWord(line120), translation, StringComparison.Ordinal);
        Assert.DoesNotContain(ReadingInterlinearTestsLexicon.FirstWord(line119), translation, StringComparison.Ordinal);
        _output.WriteLine("PSA 119:1 " + line119 + " | PSA 120:1 " + line120);
    }

    [Fact]
    public void A_translation_change_of_the_same_chapter_reopens_the_feed()
    {
        string data = DataFolder("oshb.sb", "engbsb.sb", "engasv.sb");
        using var bsb = Services(data, "engbsb");
        using var asv = Services(data, "engasv");
        var options = Options(WideWidth);
        var style = new InterlinearStyle();
        string moduleId = bsb.InterlinearModuleId!;
        using var feeds = new ReadingInterlinearFeeds();

        string key = ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 119);
        var first = feeds.Sync(bsb, moduleId, "engbsb", "PSA", 119, LoadChapter(bsb, "PSA", 119), key, options, style, null);
        Assert.NotNull(first);

        // the same chapter and module, another translation: the key changes and the feed is
        // opened again with the verse text of that translation (the old one is never reused)
        string keyAsv = ReadingInterlinear.ChapterDataKey("engasv", "PSA", 119);
        var second = feeds.Sync(asv, moduleId, "engasv", "PSA", 119, LoadChapter(asv, "PSA", 119), keyAsv, options, style, null);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Equal(2, feeds.Opens);
        Assert.NotEqual(first!.Translation(1), second!.Translation(1));

        // the same key again is the same feed: knobs retune it, nothing is read a second time
        int listings = second.VerseListReads;
        int reads = second.VerseReads;
        var again = feeds.Sync(asv, moduleId, "engasv", "PSA", 119, LoadChapter(asv, "PSA", 119), keyAsv,
            Options(NarrowWidth), style, null);
        Assert.Same(second, again);
        Assert.Equal(2, feeds.Opens);
        Assert.Equal(listings, again!.VerseListReads);
        Assert.Equal(reads, again.VerseReads);
        _output.WriteLine("engbsb: " + first.Translation(1));
        _output.WriteLine("engasv: " + again.Translation(1));
    }

    [Fact]
    public void A_chapter_switch_keeps_the_word_layouts_the_screen_already_paid_for()
    {
        // the screen keeps one word cache for its life (ReadingInterlinearFeeds.Words): the next
        // chapter opens a new source and its painters start from that cache, so the word forms
        // the reader has already seen are not laid out again
        string data = DataFolder("oshb.sb", "engbsb.sb");
        using var services = Services(data, "engbsb");
        var options = Options(WideWidth);
        var style = new InterlinearStyle();
        string moduleId = services.InterlinearModuleId!;
        var engine = InterlinearEngine();
        using var feeds = new ReadingInterlinearFeeds();

        var first = feeds.Sync(services, moduleId, "engbsb", "PSA", 119, LoadChapter(services, "PSA", 119),
            ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 119), options, style, null);
        Assert.NotNull(first);
        Assert.Same(feeds.Words, first!.Words);
        PaintScreen(first, ScreenVerses(first), engine, style, layout => first.Painter(layout));
        int missesAfterFirst = feeds.Words.Misses;
        int hitsAfterFirst = feeds.Words.Hits;

        var second = feeds.Sync(services, moduleId, "engbsb", "PSA", 120, LoadChapter(services, "PSA", 120),
            ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 120), options, style, null);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.Same(feeds.Words, second!.Words);
        Assert.True(feeds.Words.Count > 0, "the word cache is empty after the switch");

        // The first paint of the new chapter's screen through the screen's cache, measured where
        // it happens: the counters are read around that one PaintScreen, so the word layouts the
        // first chapter already paid for are visible as hits and the ones the chapter never
        // showed as misses.
        var verses = ScreenVerses(second);
        var firstWarm = new System.Diagnostics.Stopwatch();
        firstWarm.Start();
        PaintScreen(second, verses, engine, style, layout => second.Painter(layout));
        firstWarm.Stop();
        int firstWarmMisses = feeds.Words.Misses - missesAfterFirst;
        int firstWarmHits = feeds.Words.Hits - hitsAfterFirst;
        int hitsAfterWarm = feeds.Words.Hits;

        // the same screen with painters and a word cache that both start empty: what the reader
        // paid before the cache was shared across chapters
        var coldWords = new InterlinearWordLayouts();
        var coldPainters = new InterlinearPainters(coldWords);
        var firstCold = new System.Diagnostics.Stopwatch();
        firstCold.Start();
        PaintScreen(second, verses, engine, style, layout => coldPainters.For(layout, style));
        firstCold.Stop();
        int coldMisses = coldWords.Misses;

        // the same comparison as a best of five, with fresh painters on both sides (a retune or a
        // chapter switch leaves the screen with no painters at all), so only the word cache
        // differs between the two sides
        double warmBest = double.MaxValue, coldBest = double.MaxValue;
        for (int pass = 0; pass < 5; pass++)
        {
            var warmPainters = new InterlinearPainters(feeds.Words);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            PaintScreen(second, verses, engine, style, layout => warmPainters.For(layout, style));
            watch.Stop();
            warmBest = Math.Min(warmBest, watch.Elapsed.TotalMilliseconds);

            var coldFresh = new InterlinearPainters(new InterlinearWordLayouts());
            watch.Restart();
            PaintScreen(second, verses, engine, style, layout => coldFresh.For(layout, style));
            watch.Stop();
            coldBest = Math.Min(coldBest, watch.Elapsed.TotalMilliseconds);
        }
        _output.WriteLine("chapter switch PSA 119 -> 120, first paint of the new screen: warm misses "
            + firstWarmMisses + " hits " + firstWarmHits + " in " + firstWarm.Elapsed.TotalMilliseconds.ToString("F3")
            + " ms; cold misses " + coldMisses + " in " + firstCold.Elapsed.TotalMilliseconds.ToString("F3")
            + " ms; best of 5 with fresh painters: warm " + warmBest.ToString("F3") + " ms, cold "
            + coldBest.ToString("F3") + " ms; cache held " + feeds.Words.Count + " words, hits "
            + hitsAfterFirst + " -> " + hitsAfterWarm);

        Assert.True(firstWarmMisses < coldMisses,
            "the first warm paint after the switch must lay out fewer word forms than a cold one: "
            + firstWarmMisses + " vs " + coldMisses);
        Assert.True(firstWarmHits > 0, "the first warm paint after the switch must hit the cache: " + firstWarmHits);
        Assert.True(warmBest <= coldBest * 1.25,
            "warm " + warmBest.ToString("F3") + " ms vs cold " + coldBest.ToString("F3") + " ms");
    }

    // The first screen of a chapter: the verses a 760 px viewport shows of the feed.
    private static System.Collections.Generic.List<ushort> ScreenVerses(ReadingInterlinearSource source)
    {
        var verses = new System.Collections.Generic.List<ushort>(15);
        foreach (var number in Enumerable.Range(1, 15))
        {
            if (source.Layout((ushort)number) is not null)
            {
                verses.Add((ushort)number);
            }
        }
        return verses;
    }

    private static void PaintScreen(ReadingInterlinearSource source, System.Collections.Generic.List<ushort> verses,
        AwAUI.Text.TextEngine engine, InterlinearStyle style, Func<InterlinearVerseLayout, InterlinearPainter> painterOf)
    {
        var dc = new AwAUI.Graphics.DrawingContext();
        foreach (ushort verse in verses)
        {
            var layout = source.Layout(verse);
            if (layout is null)
            {
                continue;
            }
            var surface = (DrawingSurface)InterlinearVerseView.Build(painterOf(layout));
            var context = new DrawingSurfacePaintContext(dc, new Rect(0, 0, layout.Width, layout.Height),
                engine, null!, 1f);
            surface.DrawTile!(context, new Rect(0, 0, layout.Width, layout.Height));
        }
        dc.Finish();
    }

    private static AwAUI.Text.TextEngine InterlinearEngine()
    {
        var fonts = new AwAUI.Text.FontCollection();
        fonts.Register(TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        fonts.Register(TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        return new AwAUI.Text.DefaultTextEngine(fonts, null, new[] { "Gentium Book Plus", "Noto Serif Hebrew" });
    }

    [Fact]
    public void A_failed_open_is_remembered_for_the_key_and_not_tried_again()
    {
        // a data folder whose only module is a truncated file: opening it fails, and every
        // later rebuild of the same key must show the notice without opening the file again
        string data = AwAuiTestData.NewTempDir();
        string folder = Path.Combine(data, "modules");
        Directory.CreateDirectory(folder);
        string broken = Path.Combine(folder, "int_en.sb");
        byte[] real = File.ReadAllBytes(AwAuiTestData.Require(AwAuiTestData.ModuleFile("int_en.sb"), "int_en.sb"));
        File.WriteAllBytes(broken, real.AsSpan(0, 512).ToArray());

        using var services = Services(data, "int_en");
        var chapter = LoadChapterOf("engbsb.sb", "GEN", 1);
        var options = Options(WideWidth);
        using var feeds = new ReadingInterlinearFeeds();
        string moduleId = services.InterlinearModuleId ?? "int_en";
        string key = ReadingInterlinear.ChapterDataKey("int_en", "GEN", 1);

        for (int attempt = 0; attempt < 4; attempt++)
        {
            var source = feeds.Sync(services, moduleId, "int_en", "GEN", 1, chapter, key, options, new InterlinearStyle(), null);
            Assert.Null(source);
        }
        // the module has no token rows at all (the resolver refuses it) or the open failed:
        // both leave no source, and the open was attempted once
        Assert.True(feeds.Opens <= 1, "opens=" + feeds.Opens);
    }

    [Fact]
    public void An_originals_module_without_token_rows_yields_no_feed_and_no_repeat_io()
    {
        string data = DataFolder("engbsb.sb");
        using var services = Services(data, "engbsb");
        // engbsb carries an empty tokens table: the resolver takes no module, so no feed
        Assert.Null(services.InterlinearModuleId);
        using var feeds = new ReadingInterlinearFeeds();
        var chapter = LoadChapter(services, "PSA", 119);
        string key = ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 119);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Assert.Null(feeds.Sync(services, string.Empty, "engbsb", "PSA", 119, chapter, key,
                Options(WideWidth), new InterlinearStyle(), null));
        }
        Assert.Equal(0, feeds.Opens);
        Assert.Equal(string.Empty, feeds.Fault);
    }

    [Fact]
    public void A_chapter_the_originals_module_does_not_cover_says_so_instead_of_drawing_plain_text()
    {
        // ru_rlob carries token_pack rows for 31 books only (no ISA, no REV); on the phone it
        // is the only tokenised module, so the auto probe picks it and an uncovered chapter
        // used to draw the translation line alone with no notice (OQ 153 (a))
        string data = DataFolder("ru_rlob.sb", "engbsb.sb");
        using var services = Services(data, "engbsb");
        Assert.Equal("ru_rlob", services.InterlinearModuleId);

        var uncoveredChapter = LoadChapter(services, "ISA", 53);
        using var uncoveredFeeds = new ReadingInterlinearFeeds();
        var uncovered = uncoveredFeeds.Sync(services, "ru_rlob", "engbsb", "ISA", 53, uncoveredChapter,
            ReadingInterlinear.ChapterDataKey("engbsb", "ISA", 53), Options(WideWidth), new InterlinearStyle(), null);
        Assert.NotNull(uncovered);
        uncovered!.Prepare();
        Assert.Contains("ru_rlob", uncovered.Fault ?? string.Empty);
        Assert.Null(uncovered.Layout(1));

        var coveredChapter = LoadChapter(services, "GEN", 50);
        using var coveredFeeds = new ReadingInterlinearFeeds();
        var covered = coveredFeeds.Sync(services, "ru_rlob", "engbsb", "GEN", 50, coveredChapter,
            ReadingInterlinear.ChapterDataKey("engbsb", "GEN", 50), Options(WideWidth), new InterlinearStyle(), null);
        Assert.NotNull(covered);
        covered!.Prepare();
        Assert.Null(covered.Fault);
        Assert.NotNull(covered.Layout(1));
        _output.WriteLine("uncovered fault: " + uncovered.Fault);
    }

    [Fact]
    public void A_fault_raised_while_a_row_is_laid_out_reports_at_once_and_switches_rows_to_text()
    {
        // the module handle is closed under the feed: the row layout fails, the source raises
        // the fault, bumps the generation (the rows re-realize as plain verse text) and tells
        // the screen, which is what makes the notice appear without a later rebuild
        using var originals = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(originals, "PSA", 119);
        var source = new ReadingInterlinearSource(feed, Shaper(), Options(WideWidth), new InterlinearStyle(),
            () => faulted++);
        Assert.NotNull(source.Layout(1));
        int generation = source.Generation;

        originals.Dispose();
        ((IDisposable)feed).Dispose();
        Assert.Null(source.Layout(2));
        Assert.NotNull(source.Fault);
        Assert.Equal(1, faulted);
        Assert.True(source.Generation > generation, "generation " + source.Generation);
        // and the same fault is not reported twice
        Assert.Null(source.Layout(3));
        Assert.Equal(1, faulted);
        _output.WriteLine("fault: " + source.Fault);
    }

    private int faulted;

    // ------------------------------------------------------------ geometry of the feed row

    [Fact]
    public void A_verse_is_laid_out_for_the_width_of_its_feed_item_and_the_surface_takes_it()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119)!;
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        var verse = feed.Verse(1)!;
        var style = new InterlinearStyle();

        foreach (float width in new[] { WideWidth, NarrowWidth })
        {
            var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(width))!;
            var painter = new InterlinearPainter(layout, style);
            var surface = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(painter));
            // the surface is exactly the box the composer laid the verse out for: no padding
            // inside the surface, the row around it does the centring
            Assert.Equal(width, layout.Width);
            Assert.Equal(layout.Width, surface.Width);
            Assert.Equal(layout.Height, surface.Height);
            Assert.All(layout.Boxes, box => Assert.True(box.X >= -0.01f && box.X + box.Width <= width + 0.01f,
                "box '" + box.Text + "' x=" + box.X + " w=" + box.Width + " of " + width));
            _output.WriteLine("width=" + width + " height=" + layout.Height + " boxes=" + layout.Boxes.Count);
        }

        // the repeater's estimate follows the width: the narrow line wraps the same verse into
        // more lines and needs the taller estimate, not the component's single 120 px guess
        var wide = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(WideWidth))!;
        var narrow = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(NarrowWidth))!;
        Assert.True(narrow.Height > wide.Height, "narrow " + narrow.Height + " wide " + wide.Height);
        Assert.True(ReadingInterlinear.EstimatedItemHeight(WideWidth) < ReadingInterlinear.EstimatedItemHeight(NarrowWidth));
        Assert.InRange(ReadingInterlinear.EstimatedItemHeight(WideWidth), wide.Height, wide.Height * 1.5);
        Assert.InRange(ReadingInterlinear.EstimatedItemHeight(NarrowWidth), narrow.Height, narrow.Height * 1.5);
    }

    [Fact]
    public void A_tap_at_the_centre_of_a_word_box_lands_on_that_word_at_both_widths()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119)!;
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        var verse = feed.Verse(1)!;
        var style = new InterlinearStyle();

        int checkedWords = 0;
        foreach (float width in new[] { WideWidth, NarrowWidth })
        {
            var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(width))!;
            var painter = new InterlinearPainter(layout, style);
            // the surface sits in a scrolled feed: the window rect is what the click carries
            var surfaceRect = new Rect(300f, 136f, layout.Width, layout.Height);
            painter.ContentBox = new Rect(0, 0, layout.Width, layout.Height);
            foreach (var box in layout.Boxes.Where(b => b.Tier == Tier.Interlinear && b.Strong.Length > 0))
            {
                var point = new AwAUI.Point(surfaceRect.X + box.X + box.Width * 0.5f,
                    surfaceRect.Y + box.Y + box.Height * 0.5f);
                var hit = painter.TapFromRoot(point, surfaceRect);
                Assert.NotNull(hit);
                Assert.Equal(box.Strong, hit!.Value.Strong);
                Assert.Equal(box.Text, hit.Value.Text);
                Assert.Equal(Tier.Interlinear, hit.Value.Tier);
                // the screen highlights the box it was given through this index lookup
                int index = ReadingInterlinearSource.IndexOf(layout, hit.Value);
                Assert.True(index >= 0, "selection index of '" + box.Text + "'");
                Assert.Equal(box, layout.Boxes[index]);
                checkedWords++;
            }
            // a point above the verse (the header, the chapter heading) hits nothing; the screen
            // treats a tap with no box as a tap beside the card and closes it
            Assert.Null(painter.TapFromRoot(new AwAUI.Point(surfaceRect.X + 10f, surfaceRect.Y - 60f), surfaceRect));
            // the verse number is not a hit either, so a tap on it closes the card too
            var number = layout.Boxes.First(b => b.Tier == Tier.VerseNum);
            Assert.Null(painter.TapFromRoot(new AwAUI.Point(surfaceRect.X + number.X + number.Width * 0.5f,
                surfaceRect.Y + number.Y + number.Height * 0.5f), surfaceRect));
        }
        _output.WriteLine("words tapped=" + checkedWords);
        Assert.True(checkedWords >= 4, "words=" + checkedWords);
    }

    [Fact]
    public void The_greek_verse_is_laid_out_left_to_right_and_taps_its_own_words()
    {
        using var originals = OpenModule("ugnt.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("JHN", 1)!;
        using var feed = InterlinearFeed.Open(originals, "JHN", 1, chapter);
        var verse = feed.Verse(1)!;
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(WideWidth))!;
        Assert.False(layout.RightToLeft);
        Assert.Equal(InterlinearPairing.SeparateLines, layout.Pairing);

        var painter = new InterlinearPainter(layout, new InterlinearStyle());
        var greek = layout.Boxes.Where(b => b.Tier == Tier.Interlinear).ToList();
        Assert.NotEmpty(greek);
        var first = greek[0];
        Assert.True(first.X < layout.Width / 2, "first original x=" + first.X);
        Assert.False(first.Rtl);
        var rect = new Rect(0f, 0f, layout.Width, layout.Height);
        painter.ContentBox = rect;
        var hit = painter.TapFromRoot(new AwAUI.Point(first.X + first.Width * 0.5f, first.Y + first.Height * 0.5f), rect);
        Assert.NotNull(hit);
        Assert.Equal(first.Strong, hit!.Value.Strong);
        Assert.StartsWith("G", hit.Value.Strong, StringComparison.Ordinal);
        _output.WriteLine("JHN 1:1 first word strong=" + hit.Value.Strong + " surface=" + first.Text);
    }

    // ------------------------------------------------------------ the word card data

    [Fact]
    public void The_word_behind_a_tapped_box_carries_its_own_morphology_and_gloss()
    {
        // two occurrences of one Strong and lemma can differ in morphology; the card must show
        // the morphology of the tapped word, not of the first word with those Strong/lemma
        using var originals = OpenModule("ugnt.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("JHN", 1)!;
        using var feed = InterlinearFeed.Open(originals, "JHN", 1, chapter);
        var source = new ReadingInterlinearSource(feed, Shaper(), Options(WideWidth), new InterlinearStyle());

        // JHN 1 is long enough to hold a word with several occurrences of one Strong; every box
        // of the chapter must get a word whose morphology and surface are its own
        int checkedBoxes = 0, sameStrongMany = 0;
        foreach (ushort number in new ushort[] { 1, 2, 3, 4, 5, 6, 7 })
        {
            var record = feed.Verse(number)!;
            var layout = source.Layout(number)!;
            foreach (var box in layout.Boxes)
            {
                if (box.Tier != Tier.Interlinear || box.Strong.Length == 0)
                {
                    continue;
                }
                var word = source.Word(number, box);
                Assert.NotNull(word);
                Assert.Equal(box.Strong, word!.Strong);
                Assert.Equal(box.Lemma, word.Lemma);
                Assert.Equal(box.Morph, word.Morph);
                Assert.Contains(word.Surface, box.Text, StringComparison.Ordinal);
                if (record.Words.Count(w => w.Strong == box.Strong) > 1)
                {
                    // the Strong repeats in the verse: the match is the one with this morphology
                    sameStrongMany++;
                    Assert.Equal(box.Morph, word.Morph);
                }
                checkedBoxes++;
            }
        }
        _output.WriteLine("boxes checked=" + checkedBoxes + ", of a repeated Strong=" + sameStrongMany);
        Assert.True(checkedBoxes > 30, "boxes=" + checkedBoxes);
        Assert.True(sameStrongMany > 0, "no repeated Strong in the checked verses");
    }

    [Fact]
    public void Hebrew_strong_is_a_bare_number_and_the_card_adds_its_letter()
    {
        using var hebrew = OpenModule("oshb.sb");
        using var greek = OpenModule("ugnt.sb");
        using var hebrewFeed = InterlinearFeed.Open(hebrew, "PSA", 119);
        using var greekFeed = InterlinearFeed.Open(greek, "JHN", 1);
        var hebrewWord = hebrewFeed.Verse(1)!.Words.First(w => w.Strong.Length > 0);
        var greekWord = greekFeed.Verse(1)!.Words.First(w => w.Strong.Length > 0);
        Assert.All(hebrewWord.Strong, c => Assert.True(char.IsAsciiDigit(c), "hebrew strong=" + hebrewWord.Strong));
        Assert.StartsWith("G", greekWord.Strong, StringComparison.Ordinal);

        Assert.Equal("H" + hebrewWord.Strong, ReadingInterlinear.StrongLabel(hebrewWord.Strong, hebrew: true));
        Assert.Equal("G" + hebrewWord.Strong, ReadingInterlinear.StrongLabel(hebrewWord.Strong, hebrew: false));
        // a code that already carries its letter or has no number is left as the module has it
        Assert.Equal(greekWord.Strong, ReadingInterlinear.StrongLabel(greekWord.Strong, hebrew: false));
        Assert.Equal(string.Empty, ReadingInterlinear.StrongLabel(string.Empty, hebrew: true));
        Assert.Equal(AlignLang.Heb, hebrewWord.Lang);
        Assert.Equal(AlignLang.Grk, greekWord.Lang);
        Assert.True(hebrewWord.Lemma.Length > 0);
        Assert.True(greekWord.Morph.Length > 0);
        _output.WriteLine("hebrew " + hebrewWord.Strong + " -> " + ReadingInterlinear.StrongLabel(hebrewWord.Strong, true)
            + " ; greek " + greekWord.Strong);
    }

    [Fact]
    public void The_word_card_carries_the_word_strong_lemma_morph_gloss_and_the_verse_text()
    {
        using var originals = OpenModule("ugnt.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("JHN", 1)!;
        using var feed = InterlinearFeed.Open(originals, "JHN", 1, chapter);
        var source = new ReadingInterlinearSource(feed, Shaper(), Options(WideWidth), new InterlinearStyle());
        var layout = source.Layout(1)!;
        var box = layout.Boxes.First(b => b.Tier == Tier.Interlinear && b.Strong.Length > 0);
        var word = source.Word(1, box)!;

        Node card = ReadingInterlinear.WordCard("John 1:1", box, word, source.Translation(1), 1.0, () => { });
        var texts = Descendants(card).OfType<Text>().Select(t => t.Content).ToList();
        var classes = Descendants(card).OfType<Div>()
            .Where(d => (d.Class.ToString() ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("sb-word-close"))
            .ToList();

        Assert.Contains("John 1:1", texts);
        Assert.Contains(box.Text, texts);
        Assert.Contains(ReadingInterlinear.StrongLabel(word.Strong, word.Lang == AlignLang.Heb), texts);
        Assert.Contains(word.Lemma, texts);
        Assert.Contains(word.Morph, texts);
        Assert.Contains(source.Translation(1), texts);
        Assert.Single(classes);
        // the close button sits on the first row of the card and is the only clickable header node
        Assert.NotNull(classes[0]);
        // the card carries no gloss field of its own when the module has no glosses
        Assert.True(word.Gloss.Length == 0 || texts.Contains(word.Gloss));
        _output.WriteLine("card texts: " + string.Join(" | ", texts));
    }

    private static System.Collections.Generic.IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        if (node is Div div)
        {
            foreach (Node child in div.Children)
            {
                foreach (Node deeper in Descendants(child))
                {
                    yield return deeper;
                }
            }
        }
    }

    // ------------------------------------------------------------ screen wiring (AppHost sources)

    [Fact]
    public void The_screen_keeps_one_feed_policy_and_disposes_it_at_the_edges()
    {
        string screen = Screen();

        // the screen drives the feed through ReadingInterlinearFeeds and never opens a module
        // reader or a feed of its own
        Assert.Contains("private readonly ReadingInterlinearFeeds _feeds = new();", screen, StringComparison.Ordinal);
        Assert.Contains("_feeds.Sync(ReaderSession.Services", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("InterlinearFeed.Open", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("ModuleReader.Open", screen, StringComparison.Ordinal);
        Assert.Contains("_feeds.Close();", screen, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"OnUnmount\(\)\s*\{[^}]*CloseInterlinear\(\);"), screen);
        Assert.Matches(new Regex(@"if \(!on\)\s*\{\s*CloseInterlinear\(\);"), screen);
        // the loaded chapter and its key travel together: a feed is only opened with its own
        Assert.Contains("ChapterDataKey(moduleId, book, chapterNumber)", screen, StringComparison.Ordinal);
        Assert.Contains("ChapterDataKey(_moduleId, reference.Book, reference.Chapter)", screen, StringComparison.Ordinal);
        // the repeater estimate follows the width
        Assert.Contains("ReadingInterlinear.EstimatedItemHeight(_interlinearWidth)", screen, StringComparison.Ordinal);
        // the tap path is the painter's conversion; a click on the surface that hits no word box
        // (verse number, gaps, blank spot) closes the card instead of being ignored, and a word
        // tap stores the reading position like a text verse tap does
        string click = Slice(screen, "private void OnWordClick", "private void OnWordTap");
        Assert.Contains("painter.TapFromRoot(e.Position, target.GetBoundingClientRect())", click, StringComparison.Ordinal);
        Assert.Contains("ClearWordCard();", click, StringComparison.Ordinal);
        string tap = Slice(screen, "private void OnWordTap", "private void ClearWordCard");
        Assert.Contains("ReaderSession.SaveVerse(verse);", tap, StringComparison.Ordinal);
        Assert.DoesNotContain("AlwaysRepaint", screen, StringComparison.Ordinal);
    }
}

/// <summary>Handful of text helpers shared by the assertions above.</summary>
internal static class ReadingInterlinearTestsLexicon
{
    /// <summary>First word of a verse text without its trailing punctuation.</summary>
    internal static string FirstWord(string verseText)
    {
        string[] parts = verseText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? string.Empty : parts[0].Trim(',', '.', ';', ':', '!', '?');
    }
}
