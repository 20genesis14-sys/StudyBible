// Golden gate for the shaper adapter: crates/studybible-text/tests/golden/gen-1-1.txt and
// jhn-1-1.txt are harfrust output (y-up, font units). The adapter flips AwAUI's y-down internally,
// so records compare directly; RTL glyph order accepts forward or reversed run order (as the
// AOT probe did — AwAUI emits logical order, harfrust visual).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

public class ShapeGoldenTests
{
    private static AwAuiTextShaper LoadShaper(uint fontId, string fontResource)
    {
        var shaper = new AwAuiTextShaper();
        shaper.AddFont(fontId, TestData.Bytes(fontResource));
        return shaper;
    }

    private sealed class FixtureRow
    {
        public string Word = "";
        public List<int[]> Glyphs = new();
        public int Advance;
    }

    private static List<FixtureRow> ParseFixture(string text)
    {
        var rows = new List<FixtureRow>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            int bar = line.IndexOf('|');
            if (bar < 0) continue;
            var row = new FixtureRow { Word = line.Substring(0, bar) };
            string rest = line.Substring(bar + 1);
            int eq = rest.LastIndexOf('=');
            string glyphPart = eq >= 0 ? rest.Substring(0, eq) : rest;
            if (eq >= 0) row.Advance = int.Parse(rest.Substring(eq + 1), CultureInfo.InvariantCulture);
            foreach (var rec in glyphPart.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = rec.Split(':');
                if (f.Length >= 5)
                    row.Glyphs.Add(new[] { int.Parse(f[0]), int.Parse(f[1]), int.Parse(f[2]), int.Parse(f[3]), int.Parse(f[4]) });
            }
            rows.Add(row);
        }
        return rows;
    }

    private static bool CompareGlyphs(ShapedWord run, List<int[]> expected, bool reverse)
    {
        if (run.Glyphs.Count != expected.Count) return false;
        for (int i = 0; i < run.Glyphs.Count; i++)
        {
            int a = reverse ? run.Glyphs.Count - 1 - i : i;
            var g = run.Glyphs[a];
            var e = expected[i];
            if ((int)g.GlyphId != e[0]) return false;
            if (g.XAdvance != e[1]) return false;
            if (g.YAdvance != e[2]) return false;
            if (g.XOffset != e[3]) return false;
            if (g.YOffset != e[4]) return false;
        }
        return true;
    }

    private static void Gate(string fixtureResource, uint fontId, string fontResource, ShapeScript script, bool rtl)
    {
        var shaper = LoadShaper(fontId, fontResource);
        var rows = ParseFixture(TestData.Text(fixtureResource));
        int wordsPass = 0, glyphsPass = 0, glyphsTotal = 0;
        var mismatches = new StringBuilder();
        foreach (var row in rows)
        {
            glyphsTotal += row.Glyphs.Count;
            var run = shaper.Shape(fontId, row.Word, script, rtl);
            bool ok = CompareGlyphs(run, row.Glyphs, false) || CompareGlyphs(run, row.Glyphs, true);
            if (ok)
            {
                wordsPass++;
                glyphsPass += row.Glyphs.Count;
            }
            else if (mismatches.Length < 400)
            {
                mismatches.Append(CultureInfo.InvariantCulture, $"word '{row.Word}': expected {row.Glyphs.Count} glyphs, got {run.Glyphs.Count}; ");
            }
        }
        Assert.True(wordsPass == rows.Count,
            $"{fixtureResource}: words {wordsPass}/{rows.Count} glyphs {glyphsPass}/{glyphsTotal}. {mismatches}");
    }

    [Fact]
    public void Gen_1_1_hebrew_golden_100_percent()
    {
        Gate("StudyBible.Tests.gen-1-1.txt", 0, "StudyBible.Tests.NotoSerifHebrew.ttf", ShapeScript.Hebrew, rtl: true);
    }

    [Fact]
    public void Jhn_1_1_greek_golden_100_percent()
    {
        Gate("StudyBible.Tests.jhn-1-1.txt", 0, "StudyBible.Tests.GentiumBookPlus-Regular.ttf", ShapeScript.Greek, rtl: false);
    }

    [Fact]
    public void Shaper_cache_reuses_words()
    {
        var shaper = LoadShaper(0, "StudyBible.Tests.GentiumBookPlus-Regular.ttf");
        var rows = ParseFixture(TestData.Text("StudyBible.Tests.jhn-1-1.txt"));
        foreach (var row in rows)
            shaper.Shape(0, row.Word, ShapeScript.Greek, false);
        // 10 unique words of 17 — repeats must come from cache (same oracle as shape.rs test)
        Assert.True(shaper.CacheHits >= 7, $"hits={shaper.CacheHits}");
        Assert.Equal(10ul, shaper.CacheMisses);
    }
}
