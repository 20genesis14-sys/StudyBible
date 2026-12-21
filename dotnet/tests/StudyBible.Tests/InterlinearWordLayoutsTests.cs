// Word glyph-run cache of the drawn interlinear (Stage 4 perf step (a)): one laid out word
// shared by every verse and every painter of the same content, and the drawn result byte for
// byte what it was without the cache — the command hash of the recorded display list is the
// proof, the same way the M8 pixel diff was for the screens.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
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

    // What a display list draws, free of the resource indices its commands carry: the op, the
    // origin, the glyph ids and positions of every glyph run, and the raw payload of everything
    // that is not a glyph run.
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
                    text.Append("run ").Append(command.Origin.X).Append(',').Append(command.Origin.Y)
                        .Append(' ').Append(run.Size);
                    foreach (ushort glyph in run.Glyphs)
                    {
                        text.Append(' ').Append(glyph);
                    }
                    foreach (var point in run.Positions)
                    {
                        text.Append(" @").Append(point.X).Append(',').Append(point.Y);
                    }
                    text.Append('\n');
                    break;
                }
                case DrawOp.DrawGlyphRunInline:
                {
                    var command = reader.Read<DrawGlyphRunInlineCmd>();
                    reader.GetInlineGlyphRun(command, out var xs, out var glyphs);
                    text.Append("inline ").Append(command.Origin.X).Append(',').Append(command.Origin.Y)
                        .Append(' ').Append(command.Size);
                    for (int i = 0; i < glyphs.Length; i++)
                    {
                        text.Append(' ').Append(glyphs[i]).Append('@').Append(xs[i]);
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
        // it, so the resource index of a repeated word differs while every drawn glyph, position
        // and colour stays the same
        Assert.Equal(plain.CommandCount, cached.CommandCount);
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
    public void Sharing_the_word_layouts_is_not_slower_than_laying_every_word_out_alone()
    {
        var shaper = InterlinearLayoutTests.Shaper();
        var options = InterlinearLayoutTests.Options();
        var style = new InterlinearStyle();
        var verses = Verses("oshb.sb", "PSA", 119, 30, shaper, options);
        var engine = Engine();

        // the same work twice: once with the word layouts shared across the verses (what the
        // screen does now) and once with a painter of its own per verse (the code before the
        // cache, which lays every word out again). Best of five alternating passes, so a
        // collection pause of the shared test host cannot decide the comparison.
        double sharedBest = double.MaxValue, aloneBest = double.MaxValue;
        for (int pass = 0; pass < 5; pass++)
        {
            var watch = Stopwatch.StartNew();
            Paint(verses, new InterlinearPainters(), style, engine);
            watch.Stop();
            sharedBest = Math.Min(sharedBest, watch.Elapsed.TotalMilliseconds);

            watch.Restart();
            var dc = new DrawingContext();
            foreach (var verse in verses)
            {
                var surface = (DrawingSurface)InterlinearVerseView.Build(new InterlinearPainter(verse, style));
                var context = new DrawingSurfacePaintContext(dc, new Rect(0, 0, verse.Width, verse.Height),
                    engine, null!, 1f);
                surface.DrawTile!(context, new Rect(0, 0, verse.Width, verse.Height));
            }
            dc.Finish();
            watch.Stop();
            aloneBest = Math.Min(aloneBest, watch.Elapsed.TotalMilliseconds);
        }
        _output.WriteLine("first paint of 30 verses of oshb PSA 119, best of 5: with the word cache "
            + sharedBest.ToString("F3") + " ms, a painter per verse " + aloneBest.ToString("F3") + " ms");
        Assert.True(sharedBest <= aloneBest,
            "shared " + sharedBest.ToString("F3") + " ms vs alone " + aloneBest.ToString("F3") + " ms");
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
