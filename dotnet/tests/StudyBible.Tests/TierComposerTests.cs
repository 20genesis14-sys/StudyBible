// Contract gate for the tier composer port: ruth-ch1-layout.txt is the harfrust-era
// snapshot of layout_chapter(08-RUT.usfm, chapter 1) as text|x|y|width (2 decimals).
// Owner amendment: geometry AND word selection are verified per line, exact digits reported.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using StudyBible.App.Interlinear;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

public class TierComposerTests
{
    private const uint FontTranslation = 0;
    private const uint FontHebrew = 1;

    private static AwAuiTextShaper LoadShaper()
    {
        var shaper = new AwAuiTextShaper();
        shaper.AddFont(FontTranslation, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        shaper.AddFont(FontHebrew, TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        return shaper;
    }

    private static LayoutConfig Config700 => new(
        Width: 700f, TranslationSize: 17f, InterlinearSize: 13f, VerseNumSize: 11f,
        SpaceWidth: 5f, TierGap: 2f, LineGap: 8f,
        TranslationFont: FontTranslation, HebrewFont: FontHebrew, GreekFont: FontTranslation);

    private static UsfmBook ParseRuth() => UsfmParser.Parse(TestData.Text("StudyBible.Tests.08-RUT.usfm"));

    private static string Snapshot(ChapterLayout layout)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        foreach (var b in layout.Boxes)
            sb.Append(inv, $"{b.Text}|{b.X.ToString("F2", inv)}|{b.Y.ToString("F2", inv)}|{b.Width.ToString("F2", inv)}").Append('\n');
        return sb.ToString();
    }

    [Fact]
    public void Ruth_parses_full_book()
    {
        var book = ParseRuth();
        Assert.Equal(4, book.Chapters.Count);
        int total = book.Tokens.Count;
        Assert.True(total > 1500, $"tokens={total}");
        int orig = book.Tokens.Count(t => t.IsOriginal);
        int trans = total - orig;
        Assert.True(orig > 500 && trans > 900, $"orig={orig} trans={trans}");
        int withStrong = book.Tokens.Count(t => t.IsOriginal && t.Strong.Length > 0);
        Assert.Equal(orig, withStrong);
    }

    [Fact]
    public void Ruth_ch1_layout_matches_golden_geometry_and_words()
    {
        var book = ParseRuth();
        var shaper = LoadShaper();
        var layout = TierComposer.LayoutChapter(book, 1, shaper, Config700);
        Assert.NotNull(layout);
        Assert.True(layout!.Boxes.Count > 300, $"boxes={layout.Boxes.Count}");
        Assert.True(layout.Height > 500f);

        // determinism: two runs — identical snapshot (same oracle as the crate)
        var layout2 = TierComposer.LayoutChapter(book, 1, LoadShaper(), Config700);
        Assert.Equal(Snapshot(layout), Snapshot(layout2!));

        string[] actual = Snapshot(layout).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] expected = TestData.Text("StudyBible.Tests.ruth-ch1-layout.txt")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r')).ToArray();

        // word selection: the sequence of texts must match exactly, geometry too —
        // count exact line matches, word-only matches (text equal, geometry drifted) and misses
        int linesTotal = Math.Max(expected.Length, actual.Length);
        int exact = 0, wordOnly = 0;
        var diffs = new StringBuilder();
        for (int i = 0; i < linesTotal; i++)
        {
            string? e = i < expected.Length ? expected[i] : null;
            string? a = i < actual.Length ? actual[i] : null;
            if (e == a) { exact++; continue; }
            string? ew = e?.Split('|')[0];
            string? aw = a?.Split('|')[0];
            if (ew != null && ew == aw) wordOnly++;
            if (diffs.Length < 600)
                diffs.Append(CultureInfo.InvariantCulture, $"line {i}: expected [{e}] actual [{a}]; ");
        }
        Assert.True(exact == linesTotal && expected.Length == actual.Length,
            $"ruth-ch1-layout: exact {exact}/{linesTotal} lines, word-only-geometry-drift {wordOnly}, " +
            $"line counts actual {actual.Length} vs golden {expected.Length}. First diffs: {diffs}");
    }

    [Fact]
    public void Hit_test_and_stack_id_pairing()
    {
        var book = ParseRuth();
        var shaper = LoadShaper();
        var cfg = Config700 with { Width = 390f };
        var layout = TierComposer.LayoutChapter(book, 1, shaper, cfg)!;

        var vnum = layout.Boxes.First(b => b.Tier == Tier.VerseNum);
        Assert.Equal(uint.MaxValue, vnum.StackId);
        Assert.True(vnum.Height > 0f);
        Assert.Null(TierComposer.HitTest(layout, vnum.X + vnum.Width * 0.5f, vnum.Y + vnum.Height * 0.5f, 0f));

        int transIdx = -1;
        for (int i = 0; i < layout.Boxes.Count; i++)
            if (layout.Boxes[i].Tier == Tier.Translation) { transIdx = i; break; }
        Assert.True(transIdx >= 0);
        var trans = layout.Boxes[transIdx];
        Assert.True(trans.Height > 0f);
        Assert.Equal(transIdx, TierComposer.HitTest(layout, trans.X + trans.Width * 0.5f, trans.Y + trans.Height * 0.5f, 0f));

        int origIdx = -1;
        for (int i = 0; i < layout.Boxes.Count; i++)
            if (layout.Boxes[i].Tier == Tier.Interlinear && layout.Boxes[i].StackId == trans.StackId) { origIdx = i; break; }
        Assert.True(origIdx >= 0, "paired original with same stack_id");
        var orig = layout.Boxes[origIdx];
        Assert.Equal(origIdx, TierComposer.HitTest(layout, orig.X + orig.Width * 0.5f, orig.Y + orig.Height * 0.5f, 0f));

        Assert.Null(TierComposer.HitTest(layout, orig.X + orig.Width * 0.5f, orig.Y + orig.Height + 2f, 0f));
        Assert.Equal(origIdx, TierComposer.HitTest(layout, orig.X + orig.Width * 0.5f, orig.Y + orig.Height + 2f, 6f));
    }
}
