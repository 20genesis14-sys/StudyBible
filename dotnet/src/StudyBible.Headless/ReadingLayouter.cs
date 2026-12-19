// Reading-flow text layouter for the headless pilot host (M6).
// Whole-word line breaking, every verse starts a new line — the same breaking
// contract as TierComposer (App/Interlinear), minus the interlinear tier:
// the russyn module has no original-language alignment, so the pilot renders
// the translation tier only. Word widths come from ITextShaper at size = upem
// scaled to the render size, exactly like TierComposer.ShapeWord.
using System.Collections.Generic;
using System.Globalization;
using StudyBible.Core;

namespace StudyBible.Headless;

public readonly record struct LayoutWord(
    string Text, float X, float Y, float Width, int Line, ushort Verse, bool IsVerseNum, bool IsSuperscription = false);

public sealed class ReadingLayout
{
    public required float ContentWidth { get; init; }
    public required float Height { get; init; }
    public required List<LayoutWord> Words { get; init; }
    public required List<string> Lines { get; init; }
    public required float LineHeight { get; init; }
    public required int ShapedWords { get; init; }
}

public static class ReadingLayouter
{
    public static ReadingLayout Layout(
        IReadOnlyList<(ushort Number, string Text)> verses,
        ITextShaper shaper,
        uint fontId,
        float contentWidth,
        float fontSize,
        float lineHeight,
        float padding)
    {
        float upem = System.Math.Max(1, shaper.UnitsPerEm(fontId));
        int shaped = 0;

        float Measure(string word)
        {
            var run = shaper.Shape(fontId, word, ShapeScript.Cyrillic, false);
            shaped++;
            return run.Advance / upem * fontSize;
        }

        float spaceWidth = Measure(" ");
        float verseNumSize = fontSize * 0.72f;

        var words = new List<LayoutWord>();
        var lines = new List<string>();
        var lineWords = new List<(string Text, float X, float Width)>();
        float x = 0f;
        float y = padding;
        int line = 0;

        void FlushLine()
        {
            var sb = new System.Text.StringBuilder();
            float cursor = 0f;
            foreach (var (text, wx, _) in lineWords)
            {
                while (cursor < wx - 0.01f) { sb.Append(' '); cursor += spaceWidth; }
                sb.Append(text);
                cursor = wx + MeasureNoCount(text);
            }
            lines.Add(sb.ToString().TrimEnd());
            lineWords.Clear();
        }

        // Rendering-only width estimate for reconstructing the line string —
        // must not double-count shaped words (cache makes it free anyway).
        float MeasureNoCount(string word)
        {
            var run = shaper.Shape(fontId, word, ShapeScript.Cyrillic, false);
            return run.Advance / upem * fontSize;
        }

        void Newline()
        {
            FlushLine();
            line++;
            x = 0f;
            y += lineHeight;
        }

        foreach (var (number, text) in verses)
        {
            if (lineWords.Count > 0 || lines.Count > 0)
            {
                // Every verse starts a new line (TierComposer contract).
                if (lineWords.Count > 0) { Newline(); }
                else { line++; x = 0f; y += lineHeight; }
            }

            bool superscription = number == 0;
            if (!superscription)
            {
                // Verse-number label: shaped width, not a digit estimate — the label is
                // rendered as an independent superscript word, so the layout width must
                // be the real advance or the first word collides with the digits.
                float labelWidth = Measure(number.ToString(CultureInfo.InvariantCulture)) / fontSize * verseNumSize;
                words.Add(new LayoutWord(number.ToString(CultureInfo.InvariantCulture), x, y, labelWidth, line, number, true));
                lineWords.Add((number.ToString(CultureInfo.InvariantCulture), x, labelWidth));
                x += labelWidth + spaceWidth;
            }

            foreach (var word in SplitWhitespace(text))
            {
                float w = Measure(word);
                if (x + w > contentWidth && x > 0f)
                {
                    Newline();
                }
                words.Add(new LayoutWord(word, x, y, w, line, number, false, superscription));
                lineWords.Add((word, x, w));
                x += w + spaceWidth;
            }
        }
        FlushLine();

        return new ReadingLayout
        {
            ContentWidth = contentWidth,
            Height = y + lineHeight + padding,
            Words = words,
            Lines = lines,
            LineHeight = lineHeight,
            ShapedWords = shaped,
        };
    }

    /// Whitespace tokens with punctuation attached — display tokens of the reading flow
    /// (unlike TextTools.Words, which strips edge punctuation for markup-layer addressing).
    public static IEnumerable<string> SplitWhitespace(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
            if (start < i) yield return s.Substring(start, i - start);
        }
    }
}
