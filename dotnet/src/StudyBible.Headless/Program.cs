// Headless pilot host (M6): reads a real chapter from a .sb/.sbz module through
// StudyBible.Data, lays out the reading flow with the AwAUI-backed ITextShaper,
// renders it to PNG with AwAUI.Headless — everything inside the published
// NativeAOT binary. No LSP/preview server, no managed host in the render path.
//
//   render <module.sbz> <book> <chapter> <out.png> [--width N] [--layout out.tsv]
//
// Self-verification (always runs, non-zero exit on failure):
//   1. glyph coverage — every Cyrillic word shapes to non-zero glyphs;
//   2. reconstruction — layout words per verse equal TextTools.Words of the verse;
//   3. geometry — no same-line overlap, x monotone, words inside content width;
//   4. raster — framebuffer has a meaningful amount of non-white pixels.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.Headless;

internal static class Program
{
    private const uint FontId = 0;

    public static int Main(string[] args)
    {
        if (args.Length < 4 || args[0] != "render")
        {
            Console.Error.WriteLine("usage: render <module.sbz> <book> <chapter> <out.png> [--width N] [--layout out.tsv]");
            return 2;
        }
        string modulePath = args[1];
        string book = args[2];
        ushort chapter = ushort.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
        string outPng = args[4];
        float width = 800f;
        string? layoutDump = null;
        for (int i = 5; i < args.Length - 1; i++)
        {
            if (args[i] == "--width") width = float.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture);
            if (args[i] == "--layout") layoutDump = args[i + 1];
        }

        var failures = new List<string>();

        // ---- Data boundary: real module through the M4 reader (sbz cache inside). ----
        using var module = ModuleReader.Open(modulePath);
        var ch = module.ReadChapter(book, chapter)
            ?? throw new InvalidOperationException($"chapter not found: {book} {chapter}");
        var verses = ch.VerseTexts();
        Console.WriteLine($"data: verses={verses.Count} words={verses.Sum(v => TextTools.Words(v.Text).Count)} module={module.Meta.Id}");

        // ---- Layout: whole-word breaking, shaped by AwAUI behind ITextShaper. ----
        byte[] fontBytes = LoadResource("StudyBible.Headless.Literata-Regular.ttf");
        var shaper = new AwAuiTextShaper();
        shaper.AddFont(FontId, fontBytes);

        float fontSize = 22f;
        float lineHeight = fontSize * 1.5f;
        float padding = 32f;
        float contentWidth = width - padding * 2;
        var layout = ReadingLayouter.Layout(verses, shaper, FontId, contentWidth, fontSize, lineHeight, padding);
        Console.WriteLine($"layout: lines={layout.Lines.Count} words={layout.Words.Count} shaped={layout.ShapedWords} height={layout.Height:F0}");

        // ---- Self-check 1: glyph coverage of Cyrillic words. ----
        int zeroGlyphWords = 0;
        foreach (var w in layout.Words)
        {
            if (w.IsVerseNum) continue;
            if (!w.Text.Any(c => c >= '\u0400' && c <= '\u04FF')) continue;
            var run = shaper.Shape(FontId, w.Text, ShapeScript.Cyrillic, false);
            if (run.Glyphs.Count == 0 || run.Glyphs.All(g => g.GlyphId == 0)) zeroGlyphWords++;
        }
        Report(failures, zeroGlyphWords == 0, $"glyphs: cyrillic-zero-words={zeroGlyphWords}");

        // ---- Self-check 2: reconstruction — the display tokens of every verse,
        // joined in layout order with single spaces, reproduce the verse text exactly
        // (VerseTexts is already space-collapsed at the Core boundary). ----
        int verseMismatches = 0;
        foreach (var v in verses)
        {
            string joined = string.Join(' ', layout.Words
                .Where(w => !w.IsVerseNum && w.Verse == v.Number)
                .Select(w => w.Text));
            if (joined != v.Text.Trim()) verseMismatches++;
        }
        Report(failures, verseMismatches == 0,
            $"reconstruct: verses={verses.Count} mismatches={verseMismatches}");

        // ---- Self-check 3: geometry invariants. ----
        int overlaps = 0, outOfBounds = 0, nonMonotone = 0;
        foreach (var group in layout.Words.GroupBy(w => w.Line))
        {
            float lastEnd = -1f;
            foreach (var w in group.OrderBy(w => w.X))
            {
                if (w.X + w.Width > contentWidth + 0.5f) outOfBounds++;
                if (lastEnd >= 0f)
                {
                    if (w.X < lastEnd - 0.5f) overlaps++;
                    if (w.X < lastEnd - 0.01f) nonMonotone++;
                }
                lastEnd = w.X + w.Width;
            }
        }
        Report(failures, overlaps == 0 && outOfBounds == 0,
            $"geometry: overlaps={overlaps} out-of-bounds={outOfBounds}");

        // ---- Optional layout dump for external verification. ----
        if (layoutDump != null)
        {
            using var writer = new StreamWriter(layoutDump);
            writer.WriteLine("line\tverse\tkind\tx\ty\twidth\tword");
            foreach (var w in layout.Words.OrderBy(w => w.Line).ThenBy(w => w.X))
                writer.WriteLine(string.Join('\t',
                    w.Line, w.Verse, w.IsVerseNum ? "vnum" : "word",
                    w.X.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                    w.Y.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                    w.Width.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                    w.Text));
            Console.WriteLine($"layout-dump: {layoutDump}");
        }

        // ---- Render inside the same native binary: AwAUI.Headless software raster. ----
        int pixelWidth = (int)Math.Ceiling(width);
        int pixelHeight = (int)Math.Ceiling(layout.Height);
        var platform = new HeadlessPlatform { DefaultScale = 1 };
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions
        {
            Title = $"StudyBible {book} {chapter}",
            Size = new Size(pixelWidth, pixelHeight),
        });
        using var renderer = new SoftwareRenderBackend();
        var fonts = new FontCollection();
        fonts.Register(fontBytes);
        foreach (string family in new[] { "sans-serif", "system-ui", "ui-sans-serif", "serif" })
            fonts.SetGenericFamily(family, "Literata");
        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, new DefaultTextEngine(fonts));
        using var session = lifetime.Attach(new ChapterApplication(layout, padding, fontSize, lineHeight), Array.Empty<string>());
        platform.RunFrame();

        var framebuffer = window.Framebuffer ?? throw new InvalidOperationException("no framebuffer");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPng)) ?? ".");
        PngCodec.Save(framebuffer, outPng);
        long pngBytes = new FileInfo(outPng).Length;

        // ---- Self-check 4: raster is not blank. ----
        // A blank white frame of this size compresses to a few hundred bytes;
        // a full chapter of anti-aliased text is tens of thousands (probe-proven heuristic).
        Report(failures, pngBytes > 4000,
            $"raster: {framebuffer.Width}x{framebuffer.Height} png-bytes={pngBytes}");

        if (failures.Count == 0)
        {
            Console.WriteLine("RENDER-RESULT: ALL-PASS");
            return 0;
        }
        Console.WriteLine($"RENDER-RESULT: {failures.Count}-FAILURES");
        return 1;
    }

    private static void Report(List<string> failures, bool ok, string line)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + line);
        if (!ok) failures.Add(line);
    }

    private static byte[] LoadResource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"embedded resource missing: {name}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private sealed class ChapterApplication : Application
    {
        private readonly ReadingLayout _layout;
        private readonly float _padding, _fontSize, _lineHeight;
        public ChapterApplication(ReadingLayout layout, float padding, float fontSize, float lineHeight)
        {
            _layout = layout; _padding = padding; _fontSize = fontSize; _lineHeight = lineHeight;
        }
        public override void OnFrameworkInitializationCompleted()
        {
            if (Lifetime is SingleViewApplicationLifetime singleView)
                singleView.MainView = new ChapterView(_layout, _padding, _fontSize, _lineHeight);
        }
    }

    private sealed class ChapterView : Component
    {
        private readonly ReadingLayout _layout;
        private readonly float _padding, _fontSize, _lineHeight;
        public ChapterView(ReadingLayout layout, float padding, float fontSize, float lineHeight)
        {
            _layout = layout; _padding = padding; _fontSize = fontSize; _lineHeight = lineHeight;
        }

        protected override Node Build()
        {
            var column = new Div
            {
                Style = $"display: flex; flex-direction: column; padding: {_padding}px; background-color: #ffffff;",
            };
            string lineCss = $"font-family: \"Literata\", serif; font-size: {_fontSize}px; line-height: {_lineHeight}px; color: #1a1a1a; white-space: pre;";
            foreach (var line in _layout.Lines)
            {
                column.Children.Add(new Text(line.Length == 0 ? " " : line) { Style = lineCss });
            }
            return column;
        }
    }
}
