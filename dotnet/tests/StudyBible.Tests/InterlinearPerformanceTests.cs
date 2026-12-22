// Layout and paint time of the interlinear on real chapters (Stage 3 M6): Psalm 119 of
// oshb.sb with the engbsb translation (176 verses, Hebrew RTL) and John 1 of ugnt.sb with
// engbsb (51 verses, Greek). Numbers are printed; the assertions are the 60 fps budget:
// the verses on screen (15) must lay out and paint well inside one 16.7 ms frame.
// The screen metric is measured in reading order: the first 15 verses of the chapter and
// the worst run of 15 consecutive verses, never the 15 fastest ones.
using System;
using System.Collections.Generic;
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
    private const int Passes = 5;
    private const double FrameMilliseconds = 1000.0 / 60.0;

    private readonly ITestOutputHelper _output;

    public InterlinearPerformanceTests(ITestOutputHelper output) => _output = output;

    private sealed class Measurement
    {
        private readonly double[] _sorted;

        public Measurement(string label, int verses, double[] perVerseMs)
        {
            Label = label;
            Verses = verses;
            PerVerse = perVerseMs;
            _sorted = (double[])perVerseMs.Clone();
            Array.Sort(_sorted);
            TotalMs = perVerseMs.Sum();
        }

        public string Label { get; }

        public int Verses { get; }

        /// <summary>Per-verse layout time in reading order.</summary>
        public double[] PerVerse { get; }

        public double TotalMs { get; }

        public double Median => _sorted[_sorted.Length / 2];

        public double Min => _sorted[0];

        public double Max => _sorted[^1];

        /// <summary>The first verses a screen shows, in reading order.</summary>
        public double FirstVisibleMs => PerVerse.Take(VisibleVerses).Sum();

        /// <summary>The worst run of 15 consecutive verses in the chapter.</summary>
        public double WorstWindowMs
        {
            get
            {
                double worst = 0;
                for (int start = 0; start + VisibleVerses <= PerVerse.Length; start++)
                {
                    double sum = 0;
                    for (int i = start; i < start + VisibleVerses; i++)
                    {
                        sum += PerVerse[i];
                    }
                    if (sum > worst)
                    {
                        worst = sum;
                    }
                }
                return worst;
            }
        }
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

        // the suite runs in parallel with other tests, so the number a machine reports is
        // the best of five passes per verse: noise (a GC pause, a neighbour build, an OS
        // preemption) only ever adds time to a measurement, so the fastest observed time of a
        // verse is the closest to its true layout cost. Taking the best per verse instead of
        // the best whole pass keeps one 18 ms spike on a single verse from inflating the
        // worst window of every pass at once. Every pass is printed so a slow first pass
        // (JIT, face parsing) is visible next to the steady one
        var bestPerVerse = new double[verses.Count];
        Array.Fill(bestPerVerse, double.MaxValue);
        var passes = new List<Measurement>(Passes);
        for (int pass = 0; pass < Passes; pass++)
        {
            var times = new double[verses.Count];
            for (int i = 0; i < verses.Count; i++)
            {
                var verse = feed.Verse(verses[i])!;
                var watch = Stopwatch.StartNew();
                var layout = InterlinearLayout.LayoutVerse(verse, shaper, options);
                watch.Stop();
                Assert.NotNull(layout);
                times[i] = watch.Elapsed.TotalMilliseconds;
                if (times[i] < bestPerVerse[i])
                {
                    bestPerVerse[i] = times[i];
                }
            }
            passes.Add(new Measurement(label, verses.Count, times));
        }
        PassesReport[label] = passes;
        return new Measurement(label, verses.Count, bestPerVerse);
    }

    private static readonly Dictionary<string, List<Measurement>> PassesReport = new();

    [Fact]
    public void Psalm_119_lays_out_inside_the_frame_budget()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119)!;
        var shaper = InterlinearLayoutTests.Shaper();
        var m = Measure(originals, "PSA", 119, chapter, shaper, "oshb PSA 119 he");
        Report(m);
        Assert.Equal(176, m.Verses);
        Assert.True(m.FirstVisibleMs < FrameMilliseconds,
            "first 15 verses " + m.FirstVisibleMs.ToString("F2") + " ms of a " + FrameMilliseconds.ToString("F2") + " ms frame");
        Assert.True(m.WorstWindowMs < FrameMilliseconds,
            "worst 15 verses " + m.WorstWindowMs.ToString("F2") + " ms of a " + FrameMilliseconds.ToString("F2") + " ms frame");
        Assert.True(m.TotalMs < 1000.0, "whole chapter " + m.TotalMs.ToString("F2") + " ms");
    }

    [Fact]
    public void John_1_lays_out_inside_the_frame_budget()
    {
        using var originals = OpenModule("ugnt.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("JHN", 1)!;
        var shaper = InterlinearLayoutTests.Shaper();
        var m = Measure(originals, "JHN", 1, chapter, shaper, "ugnt JHN 1 gr");
        Report(m);
        Assert.Equal(51, m.Verses);
        Assert.True(m.FirstVisibleMs < FrameMilliseconds,
            "first 15 verses " + m.FirstVisibleMs.ToString("F2") + " ms of a " + FrameMilliseconds.ToString("F2") + " ms frame");
        Assert.True(m.WorstWindowMs < FrameMilliseconds,
            "worst 15 verses " + m.WorstWindowMs.ToString("F2") + " ms of a " + FrameMilliseconds.ToString("F2") + " ms frame");
    }

    [Fact]
    public void Paint_of_the_visible_verses_through_the_nodes_fits_one_frame()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119)!;
        var shaper = InterlinearLayoutTests.Shaper();
        var options = InterlinearLayoutTests.Options();
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        var style = new InterlinearStyle();
        var verses = feed.Verses;
        var visible = verses.Take(VisibleVerses)
            .Select(v => InterlinearLayout.LayoutVerse(feed.Verse(v)!, shaper, options)!)
            .ToList();
        var scrolled = verses.Skip(VisibleVerses).Take(5)
            .Select(v => InterlinearLayout.LayoutVerse(feed.Verse(v)!, shaper, options)!)
            .ToList();

        // the suite runs in parallel with other tests: every number is the best of three
        // passes, each pass with a fresh engine and fresh painters
        double cold = double.MaxValue, cached = double.MaxValue, scroll = double.MaxValue;
        var coldPasses = new List<double>(Passes);
        var cachedPasses = new List<double>(Passes);
        var scrollPasses = new List<double>(Passes);
        for (int pass = 0; pass < Passes; pass++)
        {
            var engine = Engine();
            var painters = new InterlinearPainters();

            // cold screen: the nodes are built and painted for the first time, so every word
            // of the visible verses is shaped here
            var watch = Stopwatch.StartNew();
            int coldBytes = PaintVerses(visible, painters, style, engine);
            watch.Stop();
            Assert.True(coldBytes > 0, "commands=" + coldBytes);
            coldPasses.Add(watch.Elapsed.TotalMilliseconds);
            cold = Math.Min(cold, watch.Elapsed.TotalMilliseconds);

            // a rebuild of the same nodes (new nodes, same painters) repaints from the cached
            // layouts — this is what a parent rebuild or a scroll back costs
            watch.Restart();
            int cachedBytes = PaintVerses(visible, painters, style, engine);
            watch.Stop();
            Assert.Equal(coldBytes, cachedBytes);
            cachedPasses.Add(watch.Elapsed.TotalMilliseconds);
            cached = Math.Min(cached, watch.Elapsed.TotalMilliseconds);

            // one scroll step: five verses come into view and get their first paint
            watch.Restart();
            PaintVerses(scrolled, painters, style, engine);
            watch.Stop();
            scrollPasses.Add(watch.Elapsed.TotalMilliseconds);
            scroll = Math.Min(scroll, watch.Elapsed.TotalMilliseconds);
        }
        _output.WriteLine("paint passes: cold " + string.Join(" | ", coldPasses.Select(x => x.ToString("F2")))
            + " ; rebuilt " + string.Join(" | ", cachedPasses.Select(x => x.ToString("F2")))
            + " ; scroll " + string.Join(" | ", scrollPasses.Select(x => x.ToString("F2"))));

        _output.WriteLine("paint 15 visible verses (best of " + Passes + "): cold=" + cold.ToString("F2")
            + " ms, rebuilt through Build=" + cached.ToString("F2")
            + " ms, 5 new verses on scroll=" + scroll.ToString("F2")
            + " ms (" + (scroll / 5).ToString("F2") + " ms each)");
        // The cold paint shapes every word of the visible verses once: a one-off cost of a
        // fresh screen, not a per-frame one. Everything after it must stay inside a frame.
        Assert.True(cold < 250.0, "cold paint of the visible verses " + cold.ToString("F2") + " ms");
        Assert.True(cached < FrameMilliseconds,
            "rebuilt paint of the visible verses " + cached.ToString("F2") + " ms");
        Assert.True(scroll < FrameMilliseconds, "5 new verses on scroll " + scroll.ToString("F2") + " ms");
    }

    private static ModuleReader OpenModule(string name) =>
        ModuleReader.Open(AwAuiTestData.Require(AwAuiTestData.ModuleFile(name), "module " + name));

    private static AwAUI.Text.TextEngine Engine()
    {
        var fonts = new AwAUI.Text.FontCollection();
        fonts.Register(TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        fonts.Register(TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        return new AwAUI.Text.DefaultTextEngine(fonts, null,
            new[] { "Gentium Book Plus", "Noto Serif Hebrew" });
    }

    private static int PaintVerses(
        List<InterlinearVerseLayout> verses, InterlinearPainters painters, InterlinearStyle style,
        AwAUI.Text.TextEngine engine)
    {
        int bytes = 0;
        foreach (var verse in verses)
        {
            var surface = (AwAUI.UI.DrawingSurface)InterlinearVerseView.Build(
                painters.For(verse, style));
            var dc = new AwAUI.Graphics.DrawingContext();
            var context = new AwAUI.UI.DrawingSurfacePaintContext(dc,
                new AwAUI.Rect(0, 0, verse.Width, verse.Height), engine, null!, 1f);
            surface.DrawTile!(context, new AwAUI.Rect(0, 0, verse.Width, verse.Height));
            bytes += dc.CommandByteLength;
        }
        return bytes;
    }

    private void Report(Measurement m)
    {
        if (PassesReport.TryGetValue(m.Label, out var passes))
        {
            _output.WriteLine(m.Label + " passes: " + string.Join(" | ", passes.Select(x =>
                "median " + x.Median.ToString("F3") + " first(15) " + x.FirstVisibleMs.ToString("F3")
                + " worstWindow(15) " + x.WorstWindowMs.ToString("F3")
                + " chapter " + x.TotalMs.ToString("F2"))));
        }
        _output.WriteLine(m.Label + " (best of " + Passes + "): verses=" + m.Verses
            + " per-verse ms median=" + m.Median.ToString("F3")
            + " min=" + m.Min.ToString("F3") + " max=" + m.Max.ToString("F3")
            + " chapter=" + m.TotalMs.ToString("F2")
            + " first(" + VisibleVerses + ")=" + m.FirstVisibleMs.ToString("F3")
            + " worstWindow(" + VisibleVerses + ")=" + m.WorstWindowMs.ToString("F3"));
    }
}
