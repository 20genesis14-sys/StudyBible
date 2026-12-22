// Highlight mapping of the interlinear (OQ 36, owner decision 2026-12-22): a stored verse
// highlight is a fragment of the translation text; in the interlinear the painting unit is
// the whole pair — the original word together with its translation, however many words the
// pair carries. A fragment that touches a pair by any edge paints the whole pair, in both
// rows (the original and the translation); a word is always painted whole. The fragment is
// looked up in the translation text, the covered translation words are found, and their
// pairs — the layout stacks, the composer's own pairing — paint. A pair without alignment
// paints what exists: the translation word of a separate-lines verse has no original under
// it, so the word paints alone; originals no fragment can reach through the translation are
// not invented. This layer is pure mapping over the laid out verse — no AwAUI, no IO —
// so the tests drive it without a screen.
using System;
using System.Collections.Generic;
using StudyBible.App.Interlinear;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Fragment-to-pairs mapping of one laid out interlinear verse: the translation-row words
/// with their character ranges, the translation-tier boxes in reading order, and the paint
/// expansion of covered words into whole pairs.
/// </summary>
public static class InterlinearHighlights
{
    /// <summary>One word of the translation row with its character range in the lookup text (end exclusive).</summary>
    public readonly record struct RowWord(int Start, int End);

    /// <summary>
    /// Lookup text and word map of one laid out verse. <see cref="Text"/> is the text the
    /// stored fragments resolve in: the verse translation for a separate-lines verse (the
    /// translation row is that very text, word for word) or the joined translation-row boxes
    /// for a gloss pairing. <see cref="Words"/> are the word ranges in it, in reading order;
    /// <see cref="Boxes"/> the translation-tier box of each word ordinal.
    /// </summary>
    public sealed class Map
    {
        public string Text { get; init; } = string.Empty;

        public IReadOnlyList<RowWord> Words { get; init; } = Array.Empty<RowWord>();

        public IReadOnlyList<int> Boxes { get; init; } = Array.Empty<int>();

        /// <summary>
        /// True when <see cref="Text"/> is the joined translation-row boxes instead of the
        /// verse translation itself (a gloss pairing, or the row-text fallback): the pre/post
        /// context of a stored selector is written from the reading translation, whose
        /// wording and word order are not the joined row's, so a fragment resolves exact-only
        /// here — requiring the context would match nothing at all.
        /// </summary>
        public bool ExactOnly { get; init; }

        public bool IsEmpty => Words.Count == 0 || Boxes.Count == 0;
    }

    /// <summary>
    /// Words of a translation text with their character ranges — the same splitting the
    /// layout applies (<see cref="InterlinearLayout.TranslationWordRanges"/> is the one
    /// implementation of it): whitespace splits the words, punctuation standing alone glues
    /// to the word before it. The layout builds the translation row from this exact
    /// splitting, so the word ordinal here is the translation-box ordinal there.
    /// </summary>
    public static List<RowWord> WordsWithOffsets(string text)
    {
        var ranges = InterlinearLayout.TranslationWordRanges(text);
        var words = new List<RowWord>(ranges.Count);
        foreach (var (start, end) in ranges)
        {
            words.Add(new RowWord(start, end));
        }
        return words;
    }

    /// <summary>Translation-tier box indices of the verse in reading order (the order the composer emits them).</summary>
    public static List<int> TranslationBoxes(InterlinearVerseLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var boxes = new List<int>();
        for (int i = 0; i < layout.Boxes.Count; i++)
        {
            if (layout.Boxes[i].Tier == Tier.Translation)
            {
                boxes.Add(i);
            }
        }
        return boxes;
    }

    /// <summary>
    /// Build the lookup map of one laid out verse. A separate-lines verse looks the fragment
    /// up in the verse translation itself — the row is that text split by the same rules, so
    /// ordinals correspond one to one. A gloss pairing has no translation verse text of its
    /// own row — the glosses stand in original order — so the lookup text is the joined row
    /// and a fragment finds what its wording covers there. A verse with no translation row
    /// at all (originals only) maps nothing.
    /// </summary>
    public static Map Build(InterlinearVerseLayout layout, string verseTranslation)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var boxes = TranslationBoxes(layout);
        if (boxes.Count == 0)
        {
            return new Map();
        }
        if (layout.Pairing == InterlinearPairing.SeparateLines)
        {
            var words = WordsWithOffsets(verseTranslation ?? string.Empty);
            if (words.Count == boxes.Count)
            {
                return new Map { Text = verseTranslation ?? string.Empty, Words = words, Boxes = boxes };
            }
            // a count mismatch breaks the ordinal correspondence: fall back to the row text
        }
        // The row text of the translation-tier boxes in reading order, single spaces between.
        var joined = new System.Text.StringBuilder();
        var rowWords = new List<RowWord>(boxes.Count);
        foreach (int index in boxes)
        {
            if (joined.Length > 0)
            {
                joined.Append(' ');
            }
            int start = joined.Length;
            joined.Append(layout.Boxes[index].Text);
            rowWords.Add(new RowWord(start, joined.Length));
        }
        return new Map { Text = joined.ToString(), Words = rowWords, Boxes = boxes, ExactOnly = true };
    }

    /// <summary>
    /// Ranges of a stored selector in the lookup text of the map. A separate-lines map
    /// resolves the full selector — its lookup text is the very translation the selector was
    /// written from, context included. A joined-row map resolves exact-only (see
    /// <see cref="Map.ExactOnly"/>); an exact that is ambiguous in the row paints every
    /// occurrence, the same ambiguity rule the text rows apply.
    /// </summary>
    public static List<Utf16Range> Resolve(Map map, string? frag)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (UserEntries.FragParse(frag) is not { } selector)
        {
            return new List<Utf16Range>();
        }
        return Frag.Find(map.Text, selector.Exact,
            map.ExactOnly ? string.Empty : selector.Pre,
            map.ExactOnly ? string.Empty : selector.Post);
    }

    /// <summary>
    /// Word ordinals a set of character ranges covers: a range that touches a word by any
    /// edge covers it whole — the interlinear never paints half a word.
    /// </summary>
    public static HashSet<int> CoveredWords(IReadOnlyList<RowWord> words, IEnumerable<Utf16Range> ranges)
    {
        var covered = new HashSet<int>();
        foreach (var range in ranges)
        {
            if (range.End <= range.Start)
            {
                continue;
            }
            for (int i = 0; i < words.Count; i++)
            {
                if (words[i].Start < range.End && words[i].End > range.Start)
                {
                    covered.Add(i);
                }
            }
        }
        return covered;
    }

    /// <summary>
    /// Box indices the covered word ordinals paint: the translation box of each covered word
    /// plus every box sharing its stack — the original word over or under it, so the pair
    /// paints whole in both rows. A word whose stack carries no original paints alone: what
    /// the pair has is what paints.
    /// </summary>
    public static HashSet<int> PaintedBoxes(InterlinearVerseLayout layout, Map map, ISet<int> coveredWords)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(map);
        var painted = new HashSet<int>();
        if (coveredWords.Count == 0)
        {
            return painted;
        }
        var stacks = new HashSet<uint>();
        foreach (int ordinal in coveredWords)
        {
            if (ordinal < 0 || ordinal >= map.Boxes.Count)
            {
                continue;
            }
            int box = map.Boxes[ordinal];
            painted.Add(box);
            stacks.Add(layout.Boxes[box].StackId);
        }
        for (int i = 0; i < layout.Boxes.Count; i++)
        {
            var candidate = layout.Boxes[i];
            if (candidate.Tier == Tier.VerseNum)
            {
                continue;
            }
            if (!painted.Contains(i) && stacks.Contains(candidate.StackId))
            {
                painted.Add(i);
            }
        }
        return painted;
    }

    /// <summary>
    /// The overlap rule of the text rows: spans sorted by their start and walked with a
    /// cursor — a span that starts before the cursor drops whole, its tail never paints, so
    /// overlapping fragments keep the first colour. The tag rides along so the caller knows
    /// which entry — which colour — each surviving span belongs to.
    /// </summary>
    public static List<(Utf16Range Range, T Tag)> FirstColourSpans<T>(IEnumerable<(Utf16Range Range, T Tag)> spans)
    {
        var sorted = new List<(Utf16Range Range, T Tag)>(spans);
        sorted.Sort(static (a, b) => a.Range.Start.CompareTo(b.Range.Start));
        var kept = new List<(Utf16Range Range, T Tag)>(sorted.Count);
        int pos = 0;
        foreach (var span in sorted)
        {
            if (span.Range.Start < pos || span.Range.End <= span.Range.Start)
            {
                continue;
            }
            kept.Add(span);
            pos = span.Range.End;
        }
        return kept;
    }

    /// <summary>
    /// One-call mapping of a fragment already resolved to ranges in the lookup text: covered
    /// words → their pairs → the box indices to paint.
    /// </summary>
    public static HashSet<int> PaintedBoxes(InterlinearVerseLayout layout, Map map, IEnumerable<Utf16Range> ranges) =>
        PaintedBoxes(layout, map, CoveredWords(map.Words, ranges));
}
