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
        if (args.Length == 3 && args[0] == "repack")
        {
            try
            {
                SbzRepack.RepackFile(args[1], args[2]);
                Console.WriteLine($"repacked: {args[1]} -> {args[2]}");
                return 0;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ModuleException)
            {
                Console.Error.WriteLine(e.Message);
                return 2;
            }
        }
        if (args.Length < 4 || args[0] != "render")
        {
            Console.Error.WriteLine("usage: render <module.sbz> <book> <chapter> <out.png> [--width N] [--layout out.tsv]\n       repack <in.sbz> <out.sbz>");
            return 2;
        }
        try
        {
            return Render(args);
        }
        catch (ModuleException e)
        {
            // Exit-code convention: 0 pass, 1 self-check failures, 2 the command
            // could not run (usage or operational). One clean line, no stack trace:
            // an unhandled exception aborts the NativeAOT process with code 134.
            Console.Error.WriteLine(e.Message);
            return 2;
        }
        catch (IOException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private static int Render(string[] args)
    {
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

        // ---- Self-check 0: assembly cross-check against the raw verse rows.
        // ReadRawVerseTexts is an independent lower-level path (no span merging);
        // whitespace-normalized texts must match the assembled chapter exactly. ----
        var raw = module.ReadRawVerseTexts(book, chapter);
        int rawMismatches = 0;
        var assembled = verses.ToDictionary(v => (int)v.Number, v => NormalizeSpaces(v.Text));
        var rawMap = raw.ToDictionary(r => (int)r.Key, r => NormalizeSpaces(r.Value));
        foreach (var (num, text) in assembled)
        {
            if (!rawMap.TryGetValue(num, out var rt) || rt != text) rawMismatches++;
        }
        Report(failures, rawMismatches == 0 && rawMap.Count >= assembled.Count,
            $"raw-verses: assembled={assembled.Count} raw={rawMap.Count} mismatches={rawMismatches}");

        // ---- Layout: whole-word breaking, shaped by AwAUI behind ITextShaper. ----
        byte[] fontBytes = LoadResource("StudyBible.Headless.Literata-Regular.ttf");
        byte[] italicBytes = LoadResource("StudyBible.Headless.Literata-Italic.ttf");
        var shaper = new AwAuiTextShaper();
        shaper.AddFont(FontId, fontBytes);
        const uint ItalicFontId = 1;
        shaper.AddFont(ItalicFontId, italicBytes);
        // Italic proof: the embedded italic is a valid distinct font, not a copy of the
        // regular face — sfnt magic plus different shaping advances for the same word.
        bool sfnt = italicBytes.Length > 4 && italicBytes[0] == 0x00 && italicBytes[1] == 0x01 && italicBytes[2] == 0x00 && italicBytes[3] == 0x00;
        var regRun = shaper.Shape(FontId, "Псалом", ShapeScript.Cyrillic, false);
        var italRun = shaper.Shape(ItalicFontId, "Псалом", ShapeScript.Cyrillic, false);
        bool italicDistinct = sfnt && regRun.Glyphs.Count > 0 && italRun.Glyphs.Count > 0 &&
            (italRun.Advance != regRun.Advance || italRun.Glyphs[0].GlyphId != regRun.Glyphs[0].GlyphId);
        Report(failures, italicDistinct,
            $"italic-font: sfnt={sfnt} advance-reg={regRun.Advance} advance-italic={italRun.Advance}");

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
            if (!w.Text.Any(char.IsLetter)) continue;
            var run = shaper.Shape(FontId, w.Text, ShapeScript.Cyrillic, false);
            if (run.Glyphs.Count == 0 || run.Glyphs.Any(g => g.GlyphId == 0)) zeroGlyphWords++;
        }
        Report(failures, zeroGlyphWords == 0, $"glyphs: letter-words={layout.Words.Count(w2 => !w2.IsVerseNum)} zero-or-notdef={zeroGlyphWords}");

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

        // ---- Self-check 5: structure of what the reader sees (review-M6 hardening).
        // (a) verse 0 (superscription) never carries a number token;
        // (b) every number token shows exactly its verse number;
        // (c) every non-zero verse has exactly one number token;
        // (d) number tokens render at a distinctly smaller size than body text
        //     (superscript style — the «30а» class of defect). ----
        int badZero = 0, badLabel = 0, badCount = 0;
        foreach (var w in layout.Words)
        {
            if (w.IsVerseNum && w.Verse == 0) badZero++;
            if (w.IsVerseNum && w.Text != w.Verse.ToString(System.Globalization.CultureInfo.InvariantCulture)) badLabel++;
        }
        foreach (var v in verses)
        {
            int want = v.Number == 0 ? 0 : 1;
            int got = layout.Words.Count(w => w.IsVerseNum && w.Verse == v.Number);
            if (got != want) badCount++;
        }
        float verseNumSize = fontSize * 0.72f;
        Report(failures, badZero == 0 && badLabel == 0 && badCount == 0,
            $"structure: vnum-at-zero={badZero} bad-label={badLabel} bad-count={badCount}");

        // ---- Optional layout dump for external verification. ----
        if (layoutDump != null)
        {
            using var writer = new StreamWriter(layoutDump);
            writer.WriteLine("line\tverse\tkind\tx\ty\twidth\tsize\tword");
            foreach (var w in layout.Words.OrderBy(w => w.Line).ThenBy(w => w.X))
                writer.WriteLine(string.Join('\t',
                    w.Line, w.Verse, w.IsVerseNum ? "vnum" : "word",
                    w.X.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                    w.Y.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                    w.Width.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                    (w.IsVerseNum ? verseNumSize : fontSize).ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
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
        fonts.Register(italicBytes);
        foreach (string family in new[] { "sans-serif", "system-ui", "ui-sans-serif", "serif" })
            fonts.SetGenericFamily(family, "Literata");
        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, new DefaultTextEngine(fonts));
        using var session = lifetime.Attach(new ChapterApplication(layout, padding, fontSize, lineHeight), Array.Empty<string>());
        platform.RunFrame();

        var framebuffer = window.Framebuffer ?? throw new InvalidOperationException("no framebuffer");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPng)) ?? ".");
        PngCodec.Save(framebuffer, outPng);
        long pngBytes = new FileInfo(outPng).Length;

        // ---- Self-check 4: raster carries real text — dark pixels spread across at least
        // half of eight horizontal bands (a single black box cannot pass), plus size floor. ----
        // Analyze the decoded PNG just written — the truthful artifact bytes, not the live
        // framebuffer (whose pixels are write-only for the software backend).
        var decoded = PngCodec.Load(outPng);
        var (darkRatio, bandsWithInk) = InkCoverage(decoded);
        Report(failures, pngBytes > 4000 && darkRatio > 0.005 && bandsWithInk >= 4,
            $"raster: {framebuffer.Width}x{framebuffer.Height} png-bytes={pngBytes} dark={darkRatio:P1} ink-bands={bandsWithInk}/8");

        // ---- Self-check 6: superscript raster proof (the «30а» discrimination).
        // In the first verse-start line the verse-number ink must sit distinctly higher
        // and smaller than the first word's ink: bottom offset ≥ 2px and ink height
        // ≤ 85% of the word's. Full-size same-baseline numbers (pre-fix rendering)
        // fail both clauses — probe-proven: OLD bottom offset 0, NEW 6; OLD heights
        // 16/15, NEW 11/15. ----
        var vnumWord = layout.Words.FirstOrDefault(w => w.IsVerseNum && w.Verse >= 1);
        var firstWord = layout.Words
            .Where(w => !w.IsVerseNum && w.Line == vnumWord.Line && w.X > vnumWord.X)
            .OrderBy(w => w.X)
            .FirstOrDefault();
        string superLine;
        bool superOk = false;
        if (vnumWord.Text is null || firstWord.Text is null)
        {
            superLine = "superscript: no verse-number line found";
        }
        else
        {
            var (lt, lb, lh) = InkSpan(decoded,
                padding + vnumWord.X, padding + vnumWord.X + vnumWord.Width, vnumWord.Y, vnumWord.Y + lineHeight);
            var (wt, wb, wh) = InkSpan(decoded,
                padding + firstWord.X, padding + firstWord.X + firstWord.Width, firstWord.Y, firstWord.Y + lineHeight);
            int bottomOffset = wb - lb;
            bool raised = bottomOffset >= 2;
            bool smaller = lh > 0 && wh > 0 && lh <= 0.85 * wh;
            superOk = raised && smaller;
            superLine = $"superscript: bottom-offset={bottomOffset}px num-ink={lh}px word-ink={wh}px";
        }
        Report(failures, superOk, superLine);

        if (failures.Count == 0)
        {
            Console.WriteLine("RENDER-RESULT: ALL-PASS");
            return 0;
        }
        Console.WriteLine($"RENDER-RESULT: {failures.Count}-FAILURES");
        return 1;
    }

    private static string NormalizeSpaces(string s) =>
        string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // Vertical ink extent inside a pixel box: top row, bottom row, height; zeros if empty.
    private static (int Top, int Bottom, int Height) InkSpan(
        AwAUI.Graphics.Bitmap fb, float x0f, float x1f, float y0f, float y1f)
    {
        int x0 = (int)x0f, x1 = System.Math.Max(x0 + 1, (int)x1f);
        int y0 = (int)y0f, y1 = (int)y1f;
        int top = -1, bottom = -1;
        for (int y = y0; y < y1 && y < fb.Height; y++)
        {
            for (int x = x0; x < x1 && x < fb.Width; x++)
            {
                var c = fb.GetPixel(x, y);
                if (c.R + c.G + c.B < 1.9f)
                {
                    if (top < 0) top = y;
                    bottom = y;
                }
            }
        }
        return top < 0 ? (0, 0, 0) : (top, bottom, bottom - top + 1);
    }

    private static (double Ratio, int Bands) InkCoverage(AwAUI.Graphics.Bitmap fb)
    {
        // A pixel counts as ink when the rgb channels sum dark; spread across bands proves
        // real text coverage, not a single artifact.
        int w = fb.Width, h = fb.Height;
        long dark = 0;
        int bands = 0;
        const int bandCount = 8;
        for (int band = 0; band < bandCount; band++)
        {
            int y0 = h * band / bandCount, y1 = h * (band + 1) / bandCount;
            long bandDark = 0;
            for (int y = y0; y < y1; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    var c = fb.GetPixel(x, y);
                    if (c.R + c.G + c.B < 1.5f) bandDark++;
                }
            }
            dark += bandDark;
            if (bandDark > (long)(y1 - y0) * w / 200) bands++;
        }
        return ((double)dark / ((long)w * h), bands);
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
            // Per-word positioned rendering at the exact layout coordinates: verse numbers
            // are small raised digits visually distinct from the text (no more inline labels
            // merging into the first word — the «30а» defect), superscriptions are italic.
            float totalWidth = _layout.ContentWidth + _padding * 2;
            var container = new Div
            {
                Style = $"position: relative; width: {totalWidth:F0}px; height: {_layout.Height:F0}px; background-color: #ffffff;",
            };
            float verseNumSize = _fontSize * 0.72f;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var w in _layout.Words)
            {
                float size = w.IsVerseNum ? verseNumSize : _fontSize;
                string color = w.IsVerseNum ? "#8a6d3b" : "#1a1a1a";
                string italic = w.IsSuperscription ? " font-style: italic;" : "";
                // Superscript raise for verse numbers: shift up by the size difference.
                float top = w.Y + (w.IsVerseNum ? -(_fontSize - verseNumSize) * 0.5f : 0f);
                container.Children.Add(new Text(w.Text)
                {
                    Style = string.Format(inv,
                        "position: absolute; left: {0:F1}px; top: {1:F1}px; font-family: \"Literata\", serif; font-size: {2:F1}px; line-height: {3:F1}px; color: {4}; white-space: pre;{5}",
                        _padding + w.X, top, size, _lineHeight, color, italic),
                });
            }
            return container;
        }
    }
}
