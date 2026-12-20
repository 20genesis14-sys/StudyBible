// Layout and paint time of the interlinear on real chapters (Stage 3 M6): Psalm 119 of
// oshb.sb with the engbsb translation (176 verses, Hebrew RTL) and John 1 of ugnt.sb with
// engbsb (51 verses, Greek). Numbers are printed; the assertions are the 60 fps budget:
// the verses on screen (15) must lay out and paint well inside one 16.7 ms frame.
using System;
using System.Diagnostics;
using System.Linq;
using StudyBible.App.Interlinear;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class InterlinearPerformanceTests
{
    private const int VisibleVerses = 15;
    private const double FrameMilliseconds = 1000.0 / 60.0;

    private readonly ITestOutputHelper _output;

    public InterlinearPerformanceTests(ITestOutputHelper output) => _output = output;

    private sealed record Measurement(string Label, int Verses, double[] PerVerseMs, double TotalMs)
    {
        public double Median => PerVerseMs[PerVerseMs.Length / 2];

        public double Min => PerVerseMs[0];

        public double Max => PerVerseMs[^1];

        public double VisibleMs => PerVerseMs.Take(VisibleVerses).Sum();
    }

    private static Measurement Measure(ModuleReader originals, string book, ushort chapter,
        Chapter translation, AwAuiTextShaper shaper, string label)
    {
        using var feed = InterlinearFeed.Open(originals, book, chapter, translation);
        var options = InterlinearLayoutTests.Options();
        var verses = feed.Verses;
        // warm the shaper on the first verse: the first pass pays for face parsing and the
        // shape cache the later verses reuse
        InterlinearLayout.LayoutVerse(feed.Verse(verses[0])!, shaper, options);

        var times = new double[verses.Count];
        double total = 0;
        for (int i = 0; i < verses.Count; i++)
        {
            var verse = feed.Verse(verses[i])!;
            var watch = Stopwatch.StartNew();
            var layout = InterlinearLayout.LayoutVerse(verse, shaper, options);
            watch.Stop();
            Assert.NotNull(layout);
            times[i] = watch.Elapsed.TotalMilliseconds;
            total += times[i];
        }
        Array.Sort(times);
        return new Measurement(label, verses.Count, times, total);
    }

    [Fact]
    public void Psalm_119_lays_out_inside_the_frame_budget()
    {
        using var originals = ModuleReader.Open(
            AwAuiTestData.Require(AwAuiTestData.ModuleFile("oshb.sb"), "module oshb.sb"));
        using var translations = ModuleReader.Open(
            AwAuiTestData.Require(AwAuiTestData.ModuleFile("engbsb.sb"), "module engbsb.sb"));
        var chapter = translations.ReadChapter("PSA", 119)!;
        var shaper = InterlinearLayoutTests.Shaper();
        var m = Measure(originals, "PSA", 119, chapter, shaper, "oshb PSA 119 he");
        Report(m);
        Assert.Equal(176, m.Verses);
        Assert.True(m.VisibleMs < FrameMilliseconds,
            "15 visible verses take " + m.VisibleMs.ToString("F2") + " ms of a " + FrameMilliseconds.ToString("F2") + " ms frame");
        Assert.True(m.TotalMs < 1000.0, "whole chapter " + m.TotalMs.ToString("F2") + " ms");
    }

    [Fact]
    public void John_1_lays_out_inside_the_frame_budget()
    {
        using var originals = ModuleReader.Open(
            AwAuiTestData.Require(AwAuiTestData.ModuleFile("ugnt.sb"), "module ugnt.sb"));
        using var translations = ModuleReader.Open(
            AwAuiTestData.Require(AwAuiTestData.ModuleFile("engbsb.sb"), "module engbsb.sb"));
        var chapter = translations.ReadChapter("JHN", 1)!;
        var shaper = InterlinearLayoutTests.Shaper();
        var m = Measure(originals, "JHN", 1, chapter, shaper, "ugnt JHN 1 gr");
        Report(m);
        Assert.Equal(51, m.Verses);
        Assert.True(m.VisibleMs < FrameMilliseconds,
            "15 visible verses take " + m.VisibleMs.ToString("F2") + " ms of a " + FrameMilliseconds.ToString("F2") + " ms frame");
    }

    [Fact]
    public void Painting_the_visible_verses_inside_one_frame()
    {
        using var originals = ModuleReader.Open(
            AwAuiTestData.Require(AwAuiTestData.ModuleFile("oshb.sb"), "module oshb.sb"));
        using var translations = ModuleReader.Open(
            AwAuiTestData.Require(AwAuiTestData.ModuleFile("engbsb.sb"), "module engbsb.sb"));
        var chapter = translations.ReadChapter("PSA", 119)!;
        var shaper = InterlinearLayoutTests.Shaper();
        var options = InterlinearLayoutTests.Options();
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        var fonts = new AwAUI.Text.FontCollection();
        fonts.Register(TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        fonts.Register(TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        var engine = new AwAUI.Text.DefaultTextEngine(fonts, null,
            new[] { "Gentium Book Plus", "Noto Serif Hebrew" });

        var painters = feed.Verses.Take(VisibleVerses)
            .Select(v => InterlinearLayout.LayoutVerse(feed.Verse(v)!, shaper, options)!)
            .Select(layout => new InterlinearPainter(layout, new InterlinearStyle()))
            .ToList();

        // first paint shapes every word: this is the visible-screen cost of a fresh screen
        var first = Stopwatch.StartNew();
        PaintAll(painters, engine);
        first.Stop();

        // a scroll by one verse repaints one new verse; the cached layouts make this cheap
        var again = Stopwatch.StartNew();
        PaintAll(painters, engine);
        again.Stop();

        _output.WriteLine("paint " + painters.Count + " verses: first=" + first.Elapsed.TotalMilliseconds.ToString("F2")
            + " ms cached=" + again.Elapsed.TotalMilliseconds.ToString("F2") + " ms");
        // The first paint shapes every word of the visible verses once (the one-off cost of
        // a fresh screen); scrolling reuses the shaped layouts and must stay in one frame.
        Assert.True(first.Elapsed.TotalMilliseconds < 250.0,
            "first paint of the visible verses " + first.Elapsed.TotalMilliseconds.ToString("F2") + " ms");
        Assert.True(again.Elapsed.TotalMilliseconds < FrameMilliseconds,
            "cached paint of the visible verses " + again.Elapsed.TotalMilliseconds.ToString("F2") + " ms");
    }

    private static void PaintAll(System.Collections.Generic.List<InterlinearPainter> painters, AwAUI.Text.TextEngine engine)
    {
        foreach (var painter in painters)
        {
            var dc = new AwAUI.Graphics.DrawingContext();
            var context = new AwAUI.UI.DrawingSurfacePaintContext(dc,
                new AwAUI.Rect(0, 0, painter.Verse.Width, painter.Verse.Height), engine, null!, 1f);
            painter.Paint(context, new AwAUI.Rect(0, 0, painter.Verse.Width, painter.Verse.Height));
        }
    }

    private void Report(Measurement m)
    {
        _output.WriteLine(m.Label + ": verses=" + m.Verses
            + " per-verse ms median=" + m.Median.ToString("F3")
            + " min=" + m.Min.ToString("F3") + " max=" + m.Max.ToString("F3")
            + " chapter=" + m.TotalMs.ToString("F2")
            + " visible(" + VisibleVerses + ")=" + m.VisibleMs.ToString("F3"));
    }
}
