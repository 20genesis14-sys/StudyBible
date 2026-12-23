// Port of crates/studybible-text/src/layout.rs — the two-tier tier composer.
// Tier 0 = translation (LTR reading flow), tier 1 = interlinear original under its
// anchor word. Pairs within an AlignUnit distribute by index; surplus originals join
// the last pair as a cluster, surplus translations stay without interlinear.
// Orphan originals (no translation) emit as a cluster. Line breaking is whole-word,
// every verse starts a new line, verse number is a small separate box.
// Pure deterministic functions of (book, config) behind ITextShaper — no IO, no AwAUI.
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.App.Interlinear;

public readonly record struct LayoutConfig(
    float Width,
    float TranslationSize,
    float InterlinearSize,
    float VerseNumSize,
    float SpaceWidth,
    float TierGap,
    float LineGap,
    uint TranslationFont,
    uint HebrewFont,
    uint GreekFont);

public enum Tier
{
    Translation,
    Interlinear,
    VerseNum,
}

public readonly record struct WordBox(
    IReadOnlyList<uint> TokenIds,
    string Text,
    float X,
    float Y,
    float Width,
    float Height,
    float WordWidth,
    uint StackId,
    Tier Tier,
    uint FontId,
    float Size,
    uint Chapter,
    uint Verse,
    string Strong,
    string Lemma,
    string Morph,
    bool Rtl);

public sealed record ChapterLayout(
    float Width,
    float Height,
    IReadOnlyList<WordBox> Boxes,
    uint ShapedWords);

public static class TierComposer
{
    private const uint VerseNumStackId = uint.MaxValue;

    private sealed class Stack
    {
        public List<uint>? TranslationIds;
        public string? TranslationText;
        public List<uint>? OriginalIds;
        public string? OriginalText;
        public uint Chapter;
        public uint Verse;
    }

    public static ChapterLayout? LayoutChapter(UsfmBook book, uint chapter, ITextShaper shaper, LayoutConfig cfg)
    {
        List<AlignVerse>? verses = null;
        foreach (var (c, vv) in book.Chapters)
            if (c == chapter) { verses = vv; break; }
        if (verses == null) return null;

        var stacks = new List<Stack>();
        foreach (var verse in verses)
        {
            foreach (var unit in verse.Units)
            {
                int nt = unit.Translations.Count, no = unit.Originals.Count;
                int pairs = nt < no ? nt : no;
                for (int idx = 0; idx < pairs; idx++)
                {
                    var t = book.Tokens[(int)unit.Translations[idx]];
                    var o = book.Tokens[(int)unit.Originals[idx]];
                    var oIds = new List<uint> { o.Id };
                    string oText = o.Text;
                    if (idx == pairs - 1 && no > nt)
                    {
                        for (int e = pairs; e < no; e++)
                        {
                            var ex = book.Tokens[(int)unit.Originals[e]];
                            oIds.Add(ex.Id);
                            oText += '\u2009' + ex.Text;
                        }
                    }
                    stacks.Add(new Stack
                    {
                        TranslationIds = new List<uint> { t.Id },
                        TranslationText = t.Text,
                        OriginalIds = oIds,
                        OriginalText = oText,
                        Chapter = verse.Chapter,
                        Verse = verse.Verse,
                    });
                }
                for (int ti = pairs; ti < nt; ti++)
                {
                    var t = book.Tokens[(int)unit.Translations[ti]];
                    stacks.Add(new Stack
                    {
                        TranslationIds = new List<uint> { t.Id },
                        TranslationText = t.Text,
                        Chapter = verse.Chapter,
                        Verse = verse.Verse,
                    });
                }
                if (nt == 0 && no > 0)
                {
                    var ids = new List<uint>(unit.Originals);
                    var parts = new List<string>();
                    foreach (uint oid in unit.Originals) parts.Add(book.Tokens[(int)oid].Text);
                    stacks.Add(new Stack
                    {
                        OriginalIds = ids,
                        OriginalText = string.Join('\u2009', parts),
                        Chapter = verse.Chapter,
                        Verse = verse.Verse,
                    });
                }
            }
        }

        float ShapeWord(string text, uint fontId, AlignLang lang, float size)
        {
            var (script, rtl) = lang switch
            {
                AlignLang.Heb => (ShapeScript.Hebrew, true),
                AlignLang.Grk => (ShapeScript.Greek, false),
                _ => (ShapeScript.Cyrillic, false),
            };
            var run = shaper.Shape(fontId, text, script, rtl);
            float upem = System.Math.Max(1, shaper.UnitsPerEm(fontId));
            return run.Advance / upem * size;
        }

        uint OrigFontOf(AlignLang lang) => lang switch
        {
            AlignLang.Heb => cfg.HebrewFont,
            AlignLang.Grk => cfg.GreekFont,
            _ => cfg.HebrewFont,
        };

        List<WordBox> boxes = [with(capacity: stacks.Count * 2 + verses.Count)];
        float lineHeight = cfg.TranslationSize * 1.25f + cfg.TierGap + cfg.InterlinearSize * 1.2f;
        float y = cfg.LineGap;
        float x = 0f;
        uint curVerse = 0, curCh = 0;
        uint shapedCount = 0;

        void Newline()
        {
            x = 0f;
            y += lineHeight + cfg.LineGap;
        }

        for (int si = 0; si < stacks.Count; si++)
        {
            var stack = stacks[si];
            uint stackId = (uint)si;
            if (stack.Verse != curVerse || stack.Chapter != curCh)
            {
                if (curVerse != 0) Newline();
                curVerse = stack.Verse;
                curCh = stack.Chapter;
                string label = curVerse.ToString(System.Globalization.CultureInfo.InvariantCulture);
                // width estimate by digit count — precision not needed here (same as Rust)
                float w = cfg.VerseNumSize * 0.62f * label.Length;
                boxes.Add(new WordBox(
                    System.Array.Empty<uint>(), label, x, y, w, cfg.VerseNumSize * 1.25f, w,
                    VerseNumStackId, Tier.VerseNum, cfg.TranslationFont, cfg.VerseNumSize,
                    curCh, curVerse, "", "", "", false));
                x += w + cfg.SpaceWidth;
            }

            float tW = 0f;
            if (stack.TranslationText != null)
            {
                tW = ShapeWord(stack.TranslationText, cfg.TranslationFont, AlignLang.Ru, cfg.TranslationSize);
                shapedCount++;
            }
            float oW = 0f;
            uint oFont = cfg.HebrewFont;
            bool isHeb = false;
            Token? firstOrig = null;
            if (stack.OriginalIds != null && stack.OriginalIds.Count > 0)
                firstOrig = book.Tokens[(int)stack.OriginalIds[0]];
            if (stack.OriginalText != null)
            {
                var lang = firstOrig?.Lang ?? AlignLang.Heb;
                oFont = OrigFontOf(lang);
                isHeb = lang == AlignLang.Heb;
                oW = ShapeWord(stack.OriginalText, oFont, lang, cfg.InterlinearSize);
                shapedCount++;
            }
            float width = tW > oW ? tW : oW;
            if (x + width > cfg.Width && x > 0f) Newline();

            if (stack.TranslationIds != null && stack.TranslationText != null)
            {
                boxes.Add(new WordBox(
                    stack.TranslationIds, stack.TranslationText, x, y, width,
                    cfg.TranslationSize * 1.25f, tW, stackId, Tier.Translation,
                    cfg.TranslationFont, cfg.TranslationSize, stack.Chapter, stack.Verse,
                    "", "", "", false));
            }
            if (stack.OriginalIds != null && stack.OriginalText != null)
            {
                boxes.Add(new WordBox(
                    stack.OriginalIds, stack.OriginalText, x,
                    y + cfg.TranslationSize * 1.25f + cfg.TierGap, width,
                    cfg.InterlinearSize * 1.2f, oW, stackId, Tier.Interlinear,
                    oFont, cfg.InterlinearSize, stack.Chapter, stack.Verse,
                    firstOrig?.Strong ?? "", firstOrig?.Lemma ?? "", firstOrig?.Morph ?? "", isHeb));
            }
            x += width + cfg.SpaceWidth;
        }

        return new ChapterLayout(cfg.Width, y + lineHeight + cfg.LineGap, boxes, shapedCount);
    }

    /// Find the box (never a verse number) under point (x, y). Exact rectangle hit first,
    /// otherwise nearest box within slop logical pixels.
    public static int? HitTest(ChapterLayout layout, float x, float y, float slop)
    {
        int bestIdx = -1;
        float bestD2 = 0f;
        for (int idx = 0; idx < layout.Boxes.Count; idx++)
        {
            var b = layout.Boxes[idx];
            if (b.Tier == Tier.VerseNum) continue;
            float dx = x < b.X ? b.X - x : x > b.X + b.Width ? x - (b.X + b.Width) : 0f;
            float dy = y < b.Y ? b.Y - y : y > b.Y + b.Height ? y - (b.Y + b.Height) : 0f;
            if (dx == 0f && dy == 0f) return idx;
            if (slop > 0f && dx <= slop && dy <= slop)
            {
                float d2 = dx * dx + dy * dy;
                if (bestIdx < 0 || d2 < bestD2)
                {
                    bestIdx = idx;
                    bestD2 = d2;
                }
            }
        }
        return bestIdx >= 0 ? bestIdx : null;
    }
}
