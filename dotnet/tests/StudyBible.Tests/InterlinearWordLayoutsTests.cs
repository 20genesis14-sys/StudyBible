// Word glyph-run cache of the drawn interlinear (Stage 4 perf step (a)): one laid out word
// shared by every verse, every painter and every chapter of the same content, and the drawn
// result equal to what it was without the cache. What the comparison proves: the same commands,
// the same glyph ids and positions, the same face, flags, variation and bounds and the same paint
// of every glyph run, and the same command bytes length. What it deliberately leaves out: the
// glyph-run resource index of a command — a word form drawn twice is one run in the cache and two
// runs of identical shape without it, so the recorded bytes and the display list content hash
// (which hashes resource identity) differ while every drawn pixel stays the same.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;
using AwAUI.Text;
using AwAUI.UI;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class InterlinearWordLayoutsTests
{
    private readonly ITestOutputHelper _output;

    public InterlinearWordLayoutsTests(ITestOutputHelper output) => _output = output;

    private static TextEngine Engine()
    {
        var fonts = new FontCollection();
        fonts.Register(TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        fonts.Register(TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        return new DefaultTextEngine(fonts, null, new[] { "Gentium Book Plus", "Noto Serif Hebrew" });
    }

    private static StudyBible.Data.ModuleReader Module(string name) =>
        StudyBible.Data.ModuleReader.Open(AwAuiTestData.Require(AwAuiTestData.ModuleFile(name), "module " + name));

    private static List<InterlinearVerseLayout> Verses(string module, string book, ushort chapter,
        int take, AwAuiTextShaper shaper, InterlinearLayoutOptions options, int skip = 0)
    {
        using var originals = Module(module);
        using var translations = Module("engbsb.sb");
        var translation = translations.ReadChapter(book, chapter)!;
        using var feed = InterlinearFeed.Open(originals, book, chapter, translation);
        return feed.Verses.Skip(skip).Take(take)
            .Select(number => InterlinearLayout.LayoutVerse(feed.Verse(number)!, shaper, options)!)
            .ToList();
    }

    private static DisplayList Paint(List<InterlinearVerseLayout> verses, InterlinearPainters painters,
        InterlinearStyle style, TextEngine engine)
    {
        var dc = new DrawingContext();
        foreach (var verse in verses)
        {
            var painter = painters.For(verse, style);
            var surface = (DrawingSurface)InterlinearVerseView.Build(painter);
            var context = new DrawingSurfacePaintContext(dc, new Rect(0, 0, verse.Width, verse.Height),
                engine, null!, 1f);
            surface.DrawTile!(context, new Rect(0, 0, verse.Width, verse.Height));
        }
        return dc.Finish();
    }

    // What a display list draws, with the resource index of every command replaced by the content
    // it points at: the op, the origin and paint of every drawing command, and for a glyph run its
    // face, size, flags, variation, bounds, glyph ids and positions. Everything that does not
    // reference a glyph run is compared as raw payload bytes.
    private static string Signature(DisplayList list)
    {
        var text = new System.Text.StringBuilder();
        var reader = list.GetReader();
        while (reader.MoveNext())
        {
            switch (reader.Op)
            {
                case DrawOp.DrawGlyphRun:
                {
                    var command = reader.Read<DrawGlyphRunCmd>();
                    var run = reader.GetGlyphRun(command);
                    text.Append("run ").Append(PointOf(command.Origin))
                        .Append(" paint=").Append(PaintOf(command.Paint))
                        .Append(" size=").Append(FloatOf(run.Size))
                        .Append(" flags=").Append(run.Flags)
                        .Append(" face=").Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(run.Face))
                        .Append(" variation=").Append(VariationOf(run.Variation))
                        .Append(" bounds=").Append(RectOf(run.Bounds));
                    foreach (ushort glyph in run.Glyphs)
                    {
                        text.Append(' ').Append(glyph);
                    }
                    foreach (var point in run.Positions)
                    {
                        text.Append(" @").Append(PointOf(point));
                    }
                    text.Append('\n');
                    break;
                }
                case DrawOp.DrawGlyphRunInline:
                {
                    var command = reader.Read<DrawGlyphRunInlineCmd>();
                    reader.GetInlineGlyphRun(command, out var xs, out var glyphs);
                    text.Append("inline ").Append(PointOf(command.Origin))
                        .Append(" paint=").Append(PaintOf(command.Paint))
                        .Append(" size=").Append(FloatOf(command.Size))
                        .Append(" flags=").Append(command.RunFlags)
                        .Append(" face=").Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(
                            reader.GetResource<FontFace>(command.FaceRef)));
                    for (int i = 0; i < glyphs.Length; i++)
                    {
                        text.Append(' ').Append(glyphs[i]).Append('@').Append(FloatOf(xs[i]));
                    }
                    text.Append('\n');
                    break;
                }
                default:
                    text.Append(reader.Op).Append(' ');
                    foreach (byte b in reader.Payload)
                    {
                        text.Append(b.ToString("X2"));
                    }
                    text.Append('\n');
                    break;
            }
        }
        return text.ToString();
    }

    private static string FloatOf(float value) =>
        value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    private static string PointOf(Point point) => FloatOf(point.X) + "," + FloatOf(point.Y);

    private static string RectOf(Rect rect) =>
        PointOf(new Point(rect.X, rect.Y)) + " " + FloatOf(rect.Width) + "x" + FloatOf(rect.Height);

    private static string PaintOf(in PaintData paint) =>
        "[" + FloatOf(paint.Color.R) + "," + FloatOf(paint.Color.G) + "," + FloatOf(paint.Color.B)
        + "," + FloatOf(paint.Color.A) + " brush=" + paint.BrushRef + " blend=" + paint.BlendMode + "]";

    private static string VariationOf(in FontVariation variation)
    {
        if (variation.IsDefault)
        {
            return "default";
        }
        var text = new System.Text.StringBuilder();
        foreach (var setting in variation.Settings)
        {
            text.Append(setting.Tag).Append(':').Append(FloatOf(setting.Value)).Append(';');
        }
        return text.ToString();
    }

    private static string Describe(string left, string right)
    {
        var a = left.Split('\n');
        var b = right.Split('\n');
        for (int i = 0; i < System.Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] != b[i])
            {
                return "line " + i + ": " + a[i] + " vs " + b[i];
            }
        }
        return a.Length == b.Length ? "identical" : "line count " + a.Length + " vs " + b.Length;
    }

    [Fact]
    public void One_word_form_is_laid_out_once_for_the_whole_chapter()
    {
        var shaper = InterlinearLayoutTests.Shaper();
        var options = InterlinearLayoutTests.Options();
        var style = new InterlinearStyle();
        var verses = Verses("oshb.sb", "PSA", 119, 30, shaper, options);
        var engine = Engine();

        var shared = new InterlinearPainters();
        var cold = Paint(verses, shared, style, engine);
        int missesAfterCold = shared.Words.Misses;
        int hitsAfterCold = shared.Words.Hits;
        _output.WriteLine("first paint of 30 verses: hits=" + hitsAfterCold + " misses=" + missesAfterCold
            + " words held=" + shared.Words.Count + " commands=" + cold.CommandCount);

        // the second pass over the same verses with the verses dropped (the screen's retune
        // and chapter switch do exactly this) finds every word form already laid out
        shared.Clear();
        var warm = Paint(verses, shared, style, engine);
        _output.WriteLine("second paint (painters dropped, same content): hits=" + shared.Words.Hits
            + " misses=" + shared.Words.Misses + " commands=" + warm.CommandCount);
        Assert.Equal(missesAfterCold, shared.Words.Misses);
        Assert.True(shared.Words.Hits - hitsAfterCold > missesAfterCold,
            "the second pass must answer every word from the cache: hits " + hitsAfterCold + " -> " + shared.Words.Hits);
        Assert.Equal(cold.CommandCount, warm.CommandCount);
    }

    [Fact]
    public void The_shared_cache_records_the_same_display_list_as_painting_alone()
    {
        var shaper = InterlinearLayoutTests.Shaper();
        var options = InterlinearLayoutTests.Options();
        var style = new InterlinearStyle();
        var verses = Verses("oshb.sb", "PSA", 119, 5, shaper, options);

        // one engine, one content, twice: once through the shared word cache and once with a
        // painter of its own per verse (the code before the cache)
        var engine = Engine();
        var cached = Paint(verses, new InterlinearPainters(), style, engine);
        var alone = new DrawingContext();
        foreach (var verse in verses)
        {
            var painter = new InterlinearPainter(verse, style);
            var surface = (DrawingSurface)InterlinearVerseView.Build(painter);
            var context = new DrawingSurfacePaintContext(alone, new Rect(0, 0, verse.Width, verse.Height),
                engine, null!, 1f);
            surface.DrawTile!(context, new Rect(0, 0, verse.Width, verse.Height));
        }
        var plain = alone.Finish();
        string withCache = Signature(cached);
        string withoutCache = Signature(plain);
        _output.WriteLine("cached commands=" + cached.CommandCount + " bytes=" + cached.CommandBytes.Length
            + " | alone commands=" + plain.CommandCount + " bytes=" + plain.CommandBytes.Length);
        // the command bytes differ in nothing but the glyph-run resource each command points at:
        // a word form drawn twice is one run in the cache and two runs of the same shape without
        // it, so the resource index of a repeated word — and with it the display list content
        // hash, which hashes resource identity — differs, while the command count, the byte
        // length and every drawn glyph, position, face, bound and paint stay the same
        Assert.Equal(plain.CommandCount, cached.CommandCount);
        Assert.Equal(plain.CommandBytes.Length, cached.CommandBytes.Length);
        Assert.True(withCache == withoutCache, "the drawn commands differ: " + Describe(withCache, withoutCache));
    }

    [Fact]
    public void A_retune_reuses_the_words_it_already_laid_out()
    {
        var shaper = InterlinearLayoutTests.Shaper();
        var style = new InterlinearStyle();
        var engine = Engine();
        var wide = InterlinearLayoutTests.Options();
        var narrow = new InterlinearLayoutOptions(328f, TranslationSize: 17f, InterlinearSize: 13f,
            VerseNumSize: 11f, SpaceWidth: 5f, TierGap: 2f, LineGap: 8f,
            TranslationFont: 0, HebrewFont: 1, GreekFont: 2);

        // the screen retunes its feed (window width, font scale): the verses are laid out again
        // at the new width and their painters are dropped, the word layouts stay
        var painters = new InterlinearPainters();
        var wideVerses = Verses("oshb.sb", "PSA", 119, 15, shaper, wide);
        Paint(wideVerses, painters, style, engine);
        int coldMisses = painters.Words.Misses;
        painters.Clear();

        var narrowVerses = Verses("oshb.sb", "PSA", 119, 15, shaper, narrow);
        var watch = Stopwatch.StartNew();
        var narrowList = Paint(narrowVerses, painters, style, engine);
        watch.Stop();
        _output.WriteLine("retune paints 15 verses in " + watch.Elapsed.TotalMilliseconds.ToString("F2")
            + " ms: word misses " + coldMisses + " -> " + painters.Words.Misses
            + ", hits " + painters.Words.Hits + ", commands " + narrowList.CommandCount);
        Assert.True(narrowVerses.Sum(v => v.Height) > wideVerses.Sum(v => v.Height),
            "the narrow width breaks the verses into more lines: " + narrowVerses.Sum(v => v.Height)
            + " vs " + wideVerses.Sum(v => v.Height));
        // a word layout does not depend on the line width the verses were broken at, so the
        // narrow pass lays out only the word forms the wide pass never drew
        Assert.True(painters.Words.Misses <= coldMisses,
            "misses after the retune " + painters.Words.Misses + " vs cold " + coldMisses);
    }

    [Fact]
    public void A_warm_cache_paints_a_page_without_laying_its_words_out_again()
    {
        var shaper = InterlinearLayoutTests.Shaper();
        var options = InterlinearLayoutTests.Options();
        var style = new InterlinearStyle();
        var verses = Verses("oshb.sb", "PSA", 119, 30, shaper, options);
        var engine = Engine();

        // What the screen pays for a page whose words it has already laid out (after a retune, a
        // chapter switch or a rebuild): both sides paint through **fresh painters** every pass —
        // the state a retune or a chapter switch leaves the screen in — so the painters cache
        // nothing between passes and only the word cache differs: the warm one the screen keeps
        // against a cache that starts empty. Without the word cache the warm side would lay the
        // page out again and the miss counter below would be 366, not 0.
        var warmWords = new InterlinearWordLayouts();
        var warmPainters = new InterlinearPainters(warmWords);
        Paint(verses, warmPainters, style, engine);          // the screen that filled the cache
        int cacheAfterFirstScreen = warmWords.Count;

        var coldWords = new InterlinearWordLayouts();
        Paint(verses, new InterlinearPainters(coldWords), style, engine);
        int coldMisses = coldWords.Misses;
        int coldHits = coldWords.Hits;

        double warmBest = double.MaxValue, coldBest = double.MaxValue;
        int warmMisses = 0, warmHits = 0;
        for (int pass = 0; pass < 5; pass++)
        {
            var repainters = new InterlinearPainters(warmWords);
            int misses = warmWords.Misses, hits = warmWords.Hits;
            var watch = Stopwatch.StartNew();
            Paint(verses, repainters, style, engine);
            watch.Stop();
            if (pass == 0)
            {
                warmMisses = warmWords.Misses - misses;
                warmHits = warmWords.Hits - hits;
            }
            warmBest = Math.Min(warmBest, watch.Elapsed.TotalMilliseconds);
        }
        for (int pass = 0; pass < 5; pass++)
        {
            var fresh = new InterlinearPainters(new InterlinearWordLayouts());
            var watch = Stopwatch.StartNew();
            Paint(verses, fresh, style, engine);
            watch.Stop();
            coldBest = Math.Min(coldBest, watch.Elapsed.TotalMilliseconds);
        }
        _output.WriteLine("30 verses of oshb PSA 119, fresh painters every pass: a cold cache lays out "
            + coldMisses + " word forms (" + coldHits + " hits); the screen's warm cache (" + cacheAfterFirstScreen
            + " words held) lays out " + warmMisses + " with " + warmHits + " hits; best of 5: warm "
            + warmBest.ToString("F3") + " ms, cold " + coldBest.ToString("F3") + " ms");
        Assert.Equal(0, warmMisses);
        Assert.True(warmHits > 0, "the warm pass must ask the cache: " + warmHits);
        Assert.True(coldMisses > 0, "the cold pass must lay words out: " + coldMisses);
        Assert.True(warmBest <= coldBest * 1.25,
            "warm " + warmBest.ToString("F3") + " ms vs cold " + coldBest.ToString("F3") + " ms");
    }

    [Fact]
    public void A_greek_chapter_shares_its_repeated_word_forms_too()
    {
        var shaper = InterlinearLayoutTests.Shaper();
        var options = InterlinearLayoutTests.Options();
        var style = new InterlinearStyle();
        var verses = Verses("ugnt.sb", "JHN", 1, 20, shaper, options);
        var engine = Engine();
        var painters = new InterlinearPainters();
        var list = Paint(verses, painters, style, engine);
        _output.WriteLine("ugnt JHN 1, 20 verses: hits=" + painters.Words.Hits + " misses=" + painters.Words.Misses
            + " commands=" + list.CommandCount);
        Assert.True(painters.Words.Hits > 0, "hits=" + painters.Words.Hits);
        Assert.True(painters.Words.Misses > 0, "misses=" + painters.Words.Misses);
        Assert.True(painters.Words.Count <= painters.Words.Hits + painters.Words.Misses);
    }
}
