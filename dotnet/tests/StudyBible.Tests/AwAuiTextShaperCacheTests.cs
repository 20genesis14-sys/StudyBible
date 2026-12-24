// Stage 4 perf tails A/B: the word-shape cache of AwAuiTextShaper stays bounded across a large
// reading scan, and a line-width retune of the reading interlinear never re-shapes a word.
using System;
using System.IO;
using System.Linq;
using AwAUI;
using AwAUI.Text;
using AwAUI.UI;
using StudyBible.AppHost;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class AwAuiTextShaperCacheTests
{
    private readonly ITestOutputHelper _output;

    public AwAuiTextShaperCacheTests(ITestOutputHelper output) => _output = output;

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

    private static TextEngine Engine()
    {
        var fonts = new FontCollection();
        fonts.Register(TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        fonts.Register(TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        return new DefaultTextEngine(fonts, null, new[] { "Gentium Book Plus", "Noto Serif Hebrew" });
    }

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

    private static Chapter LoadChapter(string moduleFile, string book, int chapter)
    {
        using var reader = ModuleReader.Open(AwAuiTestData.Require(
            AwAuiTestData.ModuleFile(moduleFile), "module " + moduleFile));
        return reader.ReadChapter(book, checked((ushort)chapter))
            ?? throw new Xunit.Sdk.XunitException("chapter " + book + " " + chapter + " in " + moduleFile);
    }

    [Fact]
    public void The_shape_cache_stays_bounded_and_promotes_from_the_older_generation()
    {
        var shaper = Shaper();
        int cap = AwAuiTextShaper.GenerationCapacity;
        // Two generations' worth of distinct synthetic word forms, followed by a revisit of
        // words in the current and the demoted generation.
        string[] forms = Enumerable.Range(0, cap * 2 + 64)
            .Select(i => "\u05d0" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        ShapedWord? firstInstance = null;
        foreach (string form in forms)
        {
            var shaped = shaper.Shape(1, form, ShapeScript.Hebrew, true);
            if (form == forms[cap])
            {
                firstInstance = shaped;
            }
        }
        // Two generation swaps kept the last generation plus the 64 newest forms.
        Assert.Equal(cap + 64, shaper.CacheCount);
        Assert.Equal((ulong)(2 * cap + 64), shaper.CacheMisses);

        var promoted = shaper.Shape(1, forms[cap], ShapeScript.Hebrew, true);
        Assert.Same(firstInstance, promoted);
        ulong hitsBefore = shaper.CacheHits;
        ulong missesBefore = shaper.CacheMisses;
        for (int i = 0; i < 64; i++)
        {
            var hit = shaper.Shape(1, forms[cap + i], ShapeScript.Hebrew, true);
            if (i == 0)
            {
                Assert.Same(promoted, hit);
            }
        }
        foreach (string form in forms.Skip(cap * 2).Take(64))
        {
            shaper.Shape(1, form, ShapeScript.Hebrew, true);
        }
        Assert.Equal(missesBefore, shaper.CacheMisses);
        Assert.Equal(hitsBefore + 128, shaper.CacheHits);
        // A promoted key is removed from the older generation before entering the current one,
        // so revisiting 64 older forms leaves the exact count unchanged (no double-admit).
        Assert.Equal(cap + 64, shaper.CacheCount);

        // Promotion while the current generation is full must trigger a swap without a miss
        // and still respect the two-generation bound.
        var full = Shaper();
        string[] batch(string prefix, int count) => Enumerable.Range(0, count)
            .Select(i => "\u05d1" + prefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        var firstGen = batch("a", cap + 64);
        foreach (string form in firstGen)
        {
            full.Shape(1, form, ShapeScript.Hebrew, true);
        }
        foreach (string form in batch("b", cap - 64))
        {
            full.Shape(1, form, ShapeScript.Hebrew, true);
        }
        Assert.Equal(2 * cap, full.CacheCount);
        hitsBefore = full.CacheHits;
        missesBefore = full.CacheMisses;
        // Promote one word while the current generation is full: the swap demotes that full
        // generation and drops the older one, keeping the bound with no new shape.
        full.Shape(1, firstGen[0], ShapeScript.Hebrew, true);
        Assert.Equal(missesBefore, full.CacheMisses);
        Assert.Equal(hitsBefore + 1, full.CacheHits);
        Assert.Equal(cap + 1, full.CacheCount);
        foreach (string form in batch("c", 64))
        {
            full.Shape(1, form, ShapeScript.Hebrew, true);
        }
        Assert.Equal(cap + 65, full.CacheCount);
        _output.WriteLine("bounded cache: capacity=" + cap + " count=" + shaper.CacheCount
            + " hits=" + shaper.CacheHits + " misses=" + shaper.CacheMisses
            + "; full-generation promotion count=" + full.CacheCount);
    }

    [Fact]
    public void AddFont_clears_shapes_of_both_generations()
    {
        var shaper = Shaper();
        int cap = AwAuiTextShaper.GenerationCapacity;
        string word = "\u05d1\u05e8\u05d0\u05e9\u05d9\u05ea";
        var first = shaper.Shape(1, word, ShapeScript.Hebrew, true);
        for (int i = 0; i < cap; i++)
        {
            shaper.Shape(1, "\u05d0" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ShapeScript.Hebrew, true);
        }
        Assert.Equal(cap + 1, shaper.CacheCount);
        shaper.AddFont(1, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        Assert.Equal(0, shaper.CacheCount);
        var after = shaper.Shape(1, word, ShapeScript.Hebrew, true);
        Assert.Equal((ulong)(cap + 2), shaper.CacheMisses);
        Assert.NotEqual(first.Advance, after.Advance);
    }

    [Fact]
    public void Every_key_field_is_part_of_the_cache_key()
    {
        var shaper = Shaper();
        const string greek = "\u03b1\u03b2\u03b3";
        shaper.Shape(2, greek, ShapeScript.Cyrillic, false);
        shaper.Shape(2, greek, ShapeScript.Greek, false);
        Assert.Equal((ulong)2, shaper.CacheMisses);
        Assert.Equal(2, shaper.CacheCount);

        shaper.Shape(1, "\u05d0\u05d1", ShapeScript.Hebrew, false);
        shaper.Shape(1, "\u05d0\u05d1", ShapeScript.Hebrew, true);
        Assert.Equal((ulong)4, shaper.CacheMisses);
        Assert.Equal(4, shaper.CacheCount);

        shaper.Shape(0, "\u05d0\u05d1", ShapeScript.Hebrew, true);
        Assert.Equal((ulong)5, shaper.CacheMisses);
        Assert.Equal(5, shaper.CacheCount);

        // ShapeScript.Other resolves to the same Script.Cyrillic as ShapeScript.Cyrillic, so it
        // must reuse the cached shape instead of storing a duplicate entry.
        var cyrillic = shaper.Shape(2, greek, ShapeScript.Cyrillic, false);
        var other = shaper.Shape(2, greek, ShapeScript.Other, false);
        Assert.Same(cyrillic, other);
        Assert.Equal((ulong)5, shaper.CacheMisses);
        Assert.Equal(5, shaper.CacheCount);
    }

    [Fact]
    public void A_line_width_retune_reuses_the_shaper_cache_without_a_new_miss()
    {
        string data = DataFolder("oshb.sb", "engbsb.sb");
        using var services = AppServices.Create(
            dataDirectory: data, userDataPath: AwAuiTestData.NewTempUserData(), readingModuleId: "engbsb");
        var shaper = Assert.IsType<AwAuiTextShaper>(services.Shaper);
        shaper.AddFont(0, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        shaper.AddFont(1, TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        shaper.AddFont(2, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        string moduleId = services.InterlinearModuleId!;
        var engine = Engine();
        var style = new InterlinearStyle();
        string key = ReadingInterlinear.ChapterDataKey("engbsb", "PSA", 119);

        using var feeds = new ReadingInterlinearFeeds();
        var first = feeds.Sync(services, moduleId, "engbsb", "PSA", 119, LoadChapter("engbsb.sb", "PSA", 119),
            key, Options(720f), style, null);
        Assert.NotNull(first);
        Paint(first!, engine, style);
        ulong hitsWide = shaper.CacheHits;
        ulong missesWide = shaper.CacheMisses;
        int wordHitsWide = feeds.Words.Hits;
        int wordMissesWide = feeds.Words.Misses;
        int generationWide = first!.Generation;

        var retuned = feeds.Sync(services, moduleId, "engbsb", "PSA", 119, LoadChapter("engbsb.sb", "PSA", 119),
            key, Options(328f), style, null);
        Assert.Same(first, retuned);
        Assert.Equal(generationWide + 1, retuned!.Generation);
        Paint(retuned, engine, style);
        ulong hitsNarrow = shaper.CacheHits;
        ulong missesNarrow = shaper.CacheMisses;

        Assert.Equal(missesWide, missesNarrow);
        Assert.True(hitsNarrow > hitsWide);
        Assert.Equal(wordMissesWide, feeds.Words.Misses);
        _output.WriteLine("retune 720 -> 328 px, 15 verses of oshb PSA 119: shaper hits " + hitsWide
            + " -> " + hitsNarrow + ", misses " + missesWide + " -> " + missesNarrow
            + "; word-layout misses " + wordMissesWide + " -> " + feeds.Words.Misses
            + ", hits " + wordHitsWide + " -> " + feeds.Words.Hits
            + "; shaper cache count=" + shaper.CacheCount);
    }

    private static void Paint(ReadingInterlinearSource source, TextEngine engine, InterlinearStyle style)
    {
        var dc = new AwAUI.Graphics.DrawingContext();
        for (ushort verse = 1; verse <= 15; verse++)
        {
            var layout = source.Layout(verse);
            if (layout is null) continue;
            var surface = (DrawingSurface)InterlinearVerseView.Build(source.Painter(layout));
            var context = new DrawingSurfacePaintContext(dc, new Rect(0, 0, layout.Width, layout.Height),
                engine, null!, 1f);
            surface.DrawTile!(context, new Rect(0, 0, layout.Width, layout.Height));
        }
        dc.Finish();
    }
}
