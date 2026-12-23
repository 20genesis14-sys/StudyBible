// One verse of the interlinear laid out (Stage 3 M6): the tier composer stays the single
// source of geometry, this layer decides what may honestly be paired with what. A word is
// paired with a translation word only when the module carries that pairing itself (a gloss
// on the word, int_en style); a verse whose originals carry no gloss and no per-word
// translation link is laid out as two lines — the translation verse text, then the
// originals — so no pair is invented by position (docs/OPEN-QUESTIONS.md 105). Nothing is
// laid out per chapter: the caller lays out the verses the virtualizer shows.
using System;
using System.Collections.Generic;
using StudyBible.App.Interlinear;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>How the words of a verse were put together with the translation.</summary>
public enum InterlinearPairing
{
    /// <summary>Every word carries its own gloss: the gloss sits over the word it belongs to.</summary>
    Gloss,

    /// <summary>
    /// No word-level translation link in the data: the translation verse text is its own
    /// line above the originals, and the originals stand alone below.
    /// </summary>
    SeparateLines,

    /// <summary>Originals only, one stack per word, no translation at all.</summary>
    OriginalsOnly,
}

/// <summary>Layout knobs of one interlinear verse; mirrors <see cref="LayoutConfig"/> plus the RTL rule.</summary>
public sealed record InterlinearLayoutOptions(
    float Width,
    float TranslationSize = 17f,
    float InterlinearSize = 13f,
    float VerseNumSize = 11f,
    float SpaceWidth = 5f,
    float TierGap = 2f,
    float LineGap = 8f,
    uint TranslationFont = 0,
    uint HebrewFont = 1,
    uint GreekFont = 2,
    bool MirrorRtl = true)
{
    public LayoutConfig ToConfig() => new(
        Width, TranslationSize, InterlinearSize, VerseNumSize, SpaceWidth, TierGap, LineGap,
        TranslationFont, HebrewFont, GreekFont);
}

/// <summary>
/// A laid out verse: the boxes, the direction its originals read in, its number and how the
/// translation was paired with the originals.
/// </summary>
public sealed record InterlinearVerseLayout(
    ChapterLayout Layout,
    bool RightToLeft,
    ushort Verse,
    InterlinearPairing Pairing)
{
    public float Width => Layout.Width;

    public float Height => Layout.Height;

    public IReadOnlyList<WordBox> Boxes => Layout.Boxes;
}

/// <summary>Per-verse interlinear layout over <see cref="TierComposer"/>.</summary>
public static class InterlinearLayout
{
    // Punctuation that belongs to the word before it, the same glue the USFM parser applies
    // to a translation line (UsfmParser: lone punctuation joins the previous token).
    private static readonly char[] GluePunctuation =
        { ',', '.', ';', ':', '?', '!', '\u2014', '\u2013', '\u00BB', '\u00AB', ')', '(', '\u2026' };

    /// <summary>What the data of this verse allows: glosses per word, a translation text, or neither.</summary>
    public static InterlinearPairing PairingOf(InterlinearVerse verse)
    {
        ArgumentNullException.ThrowIfNull(verse);
        if (verse.Words.Count > 0 && EveryWordHasGloss(verse))
        {
            return InterlinearPairing.Gloss;
        }
        return verse.Translation.Trim().Length > 0
            ? InterlinearPairing.SeparateLines
            : InterlinearPairing.OriginalsOnly;
    }

    /// <summary>
    /// Lay out one verse. The composer lays out a whole book chapter, so every part of the
    /// verse is handed to it as a single-verse book: geometry, line breaking and the verse
    /// number stay the composer's.
    /// </summary>
    public static InterlinearVerseLayout? LayoutVerse(
        InterlinearVerse verse, ITextShaper shaper, InterlinearLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(verse);
        ArgumentNullException.ThrowIfNull(shaper);
        ArgumentNullException.ThrowIfNull(options);
        var cfg = options.ToConfig();
        var pairing = PairingOf(verse);
        bool rtl = verse.RightToLeft;
        var parts = new List<(ChapterLayout Layout, bool Mirror)>(2);
        switch (pairing)
        {
            case InterlinearPairing.Gloss:
                if (Compose(GlossBook(verse), verse, shaper, cfg, numbered: true) is { } gloss)
                {
                    parts.Add((gloss, options.MirrorRtl && rtl));
                }
                break;
            case InterlinearPairing.SeparateLines:
                if (Compose(TranslationBook(verse), verse, shaper, cfg, numbered: true) is { } translation)
                {
                    parts.Add((translation, false));
                }
                if (Compose(OriginalsBook(verse, numbered: false), verse, shaper, cfg, numbered: false) is { } originals)
                {
                    parts.Add((originals, options.MirrorRtl && rtl));
                }
                break;
            default:
                if (Compose(OriginalsBook(verse), verse, shaper, cfg, numbered: true) is { } alone)
                {
                    parts.Add((alone, options.MirrorRtl && rtl));
                }
                break;
        }
        if (parts.Count == 0)
        {
            return null;
        }
        var stacked = Stack(parts, options.Width);
        return new InterlinearVerseLayout(stacked, options.MirrorRtl && rtl, verse.Verse, pairing);
    }

    /// <summary>Lay out the given verses of a feed in order; missing verses are skipped.</summary>
    public static List<(ushort Verse, InterlinearVerseLayout Layout)> LayoutVerses(
        InterlinearFeed feed, IReadOnlyList<ushort> verses, ITextShaper shaper, InterlinearLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(feed);
        ArgumentNullException.ThrowIfNull(verses);
        var result = new List<(ushort, InterlinearVerseLayout)>(verses.Count);
        foreach (ushort number in verses)
        {
            if (feed.Verse(number) is not { } verse)
            {
                continue;
            }
            if (LayoutVerse(verse, shaper, options) is { } layout)
            {
                result.Add((number, layout));
            }
        }
        return result;
    }

    /// <summary>
    /// Single-verse book of the gloss tier: every original word paired with its own gloss,
    /// the pairing the module states word by word (int_en). No surplus, no clusters.
    /// </summary>
    public static UsfmBook GlossBook(InterlinearVerse verse) => GlossBook(verse, numbered: true);

    private static UsfmBook GlossBook(InterlinearVerse verse, bool numbered)
    {
        ArgumentNullException.ThrowIfNull(verse);
        var book = new UsfmBook();
        var aligned = new AlignVerse { Chapter = LabelChapter(verse, numbered), Verse = LabelVerse(verse, numbered) };
        foreach (var word in verse.Words)
        {
            var unit = new AlignUnit();
            uint translationId = (uint)book.Tokens.Count;
            book.Tokens.Add(new Token(translationId, word.Gloss, AlignLang.Ru, string.Empty,
                string.Empty, string.Empty, LabelChapter(verse, numbered), LabelVerse(verse, numbered), IsOriginal: false));
            uint originalId = (uint)book.Tokens.Count;
            book.Tokens.Add(new Token(originalId, word.Surface, word.Lang, word.Strong, word.Lemma,
                word.Morph, LabelChapter(verse, numbered), LabelVerse(verse, numbered), IsOriginal: true));
            unit.Translations.Add(translationId);
            unit.Originals.Add(originalId);
            aligned.Units.Add(unit);
            aligned.Tokens.Add(originalId);
        }
        if (aligned.Units.Count > 0)
        {
            book.Chapters.Add((LabelChapter(verse, numbered), new List<AlignVerse> { aligned }));
        }
        return book;
    }

    /// <summary>
    /// Single-verse book of the translation line: the words of the verse text, each on its
    /// own, with nothing under them.
    /// </summary>
    public static UsfmBook TranslationBook(InterlinearVerse verse) => TranslationBook(verse, numbered: true);

    private static UsfmBook TranslationBook(InterlinearVerse verse, bool numbered)
    {
        ArgumentNullException.ThrowIfNull(verse);
        var book = new UsfmBook();
        var aligned = new AlignVerse { Chapter = LabelChapter(verse, numbered), Verse = LabelVerse(verse, numbered) };
        foreach (string word in TranslationWords(verse.Translation))
        {
            uint id = (uint)book.Tokens.Count;
            book.Tokens.Add(new Token(id, word, AlignLang.Ru, string.Empty, string.Empty,
                string.Empty, LabelChapter(verse, numbered), LabelVerse(verse, numbered), IsOriginal: false));
            var unit = new AlignUnit();
            unit.Translations.Add(id);
            aligned.Units.Add(unit);
        }
        if (aligned.Units.Count > 0)
        {
            book.Chapters.Add((LabelChapter(verse, numbered), new List<AlignVerse> { aligned }));
        }
        return book;
    }

    /// <summary>
    /// Single-verse book of the originals alone: one stack per word, so a long verse still
    /// breaks between words and nothing claims to translate a word it does not.
    /// </summary>
    public static UsfmBook OriginalsBook(InterlinearVerse verse) => OriginalsBook(verse, numbered: true);

    /// <summary>
    /// Book of the originals. <paramref name="numbered"/> false lays it out as a
    /// continuation of the verse: the composer emits its verse number only when the verse or
    /// chapter changes, so a part that opens at chapter 0 / verse 0 carries no number and its
    /// words start at the left edge; the real numbers are put back on the boxes afterwards.
    /// </summary>
    private static UsfmBook OriginalsBook(InterlinearVerse verse, bool numbered)
    {
        ArgumentNullException.ThrowIfNull(verse);
        var book = new UsfmBook();
        var aligned = new AlignVerse { Chapter = LabelChapter(verse, numbered), Verse = LabelVerse(verse, numbered) };
        foreach (var word in verse.Words)
        {
            uint id = (uint)book.Tokens.Count;
            book.Tokens.Add(new Token(id, word.Surface, word.Lang, word.Strong, word.Lemma,
                word.Morph, LabelChapter(verse, numbered), LabelVerse(verse, numbered), IsOriginal: true));
            var unit = new AlignUnit();
            unit.Originals.Add(id);
            aligned.Units.Add(unit);
            aligned.Tokens.Add(id);
        }
        if (aligned.Units.Count > 0)
        {
            book.Chapters.Add((LabelChapter(verse, numbered), new List<AlignVerse> { aligned }));
        }
        return book;
    }

    private static uint LabelChapter(InterlinearVerse verse, bool numbered) => numbered ? verse.Chapter : 0u;

    private static uint LabelVerse(InterlinearVerse verse, bool numbered) => numbered ? verse.Verse : 0u;

    /// <summary>
    /// Words of a translation verse text. Whitespace splits the words; punctuation standing
    /// alone glues to the word before it, so "Бог , свет" lays out as two words, not three.
    /// </summary>
    public static List<string> TranslationWords(string text)
    {
        var tokens = TranslationTokens(text);
        var words = new List<string>();
        foreach (var (start, end, glued) in tokens)
        {
            // glued punctuation joins the word before it without the whitespace between
            if (glued && words.Count > 0)
            {
                words[words.Count - 1] += text.Substring(start, end - start);
            }
            else
            {
                words.Add(text.Substring(start, end - start));
            }
        }
        return words;
    }

    /// <summary>
    /// Character ranges of the words of a translation verse text (end exclusive) — the
    /// splitting of <see cref="TranslationWords"/> with the offsets a fragment lookup needs:
    /// punctuation standing alone extends the range of the word before it instead of opening
    /// a word of its own. The one implementation of the glue both the layout and the
    /// highlight mapping split by, so their word ordinals always correspond.
    /// </summary>
    public static List<(int Start, int End)> TranslationWordRanges(string text)
    {
        var tokens = TranslationTokens(text);
        var ranges = new List<(int Start, int End)>();
        foreach (var (start, end, glued) in tokens)
        {
            // a lookup range is contiguous in the text, so glued punctuation extends the
            // range of the word before it over the whitespace between them
            if (glued && ranges.Count > 0)
            {
                ranges[ranges.Count - 1] = (ranges[ranges.Count - 1].Start, end);
            }
            else
            {
                ranges.Add((start, end));
            }
        }
        return ranges;
    }

    // Raw whitespace-split tokens of a translation text with the glue decision of each:
    // punctuation standing alone glues to the word before it. The one scan both public
    // splittings map over, so the layout and the highlight lookup never drift apart.
    private static List<(int Start, int End, bool Glued)> TranslationTokens(string text)
    {
        var tokens = new List<(int Start, int End, bool Glued)>();
        if (string.IsNullOrEmpty(text))
        {
            return tokens;
        }
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                i++;
            }
            if (i == start)
            {
                break;
            }
            bool glued = tokens.Count > 0 && IsPunctuationOnly(text.Substring(start, i - start));
            tokens.Add((start, i, glued));
        }
        return tokens;
    }

    /// <summary>
    /// Mirror a right-to-left layout: every box keeps its line and its stack but flips to
    /// the other side of the line, so the first word of the verse ends up on the right and a
    /// gloss stays over the word it belongs to.
    /// </summary>
    public static ChapterLayout Mirror(ChapterLayout layout, float width)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var boxes = new List<WordBox>(layout.Boxes.Count);
        foreach (var box in layout.Boxes)
        {
            boxes.Add(box with { X = width - (box.X + box.Width) });
        }
        return layout with { Boxes = boxes };
    }

    private static bool IsPunctuationOnly(string word)
    {
        foreach (char c in word)
        {
            bool glue = false;
            foreach (char p in GluePunctuation)
            {
                if (c == p)
                {
                    glue = true;
                    break;
                }
            }
            if (!glue)
            {
                return false;
            }
        }
        return word.Length > 0;
    }

    private static bool EveryWordHasGloss(InterlinearVerse verse)
    {
        for (int i = 0; i < verse.Words.Count; i++)
        {
            if (verse.Words[i].Gloss.Length == 0)
            {
                return false;
            }
        }
        return true;
    }

    private static ChapterLayout? Compose(
        UsfmBook book, InterlinearVerse verse, ITextShaper shaper, LayoutConfig cfg, bool numbered)
    {
        if (book.Chapters.Count == 0)
        {
            return null;
        }
        var layout = TierComposer.LayoutChapter(book, numbered ? verse.Chapter : 0u, shaper, cfg);
        if (layout is null || numbered)
        {
            return layout;
        }
        var boxes = new List<WordBox>(layout.Boxes.Count);
        foreach (var box in layout.Boxes)
        {
            boxes.Add(box with { Chapter = verse.Chapter, Verse = verse.Verse });
        }
        return layout with { Boxes = boxes };
    }

    /// <summary>
    /// Stack the parts of one verse: the verse number stays on the first part, later parts
    /// drop it and close the gap it left on their first line; each part is mirrored on its
    /// own, so a translation line stays left-to-right even over a Hebrew original.
    /// </summary>
    private static ChapterLayout Stack(List<(ChapterLayout Layout, bool Mirror)> parts, float width)
    {
        int boxCount = 0;
        foreach (var part in parts)
        {
            boxCount += part.Layout.Boxes.Count;
        }
        List<WordBox> boxes = [with(capacity: boxCount)];
        float y = 0f;
        uint shaped = 0;
        uint stackBase = 0;
        for (int i = 0; i < parts.Count; i++)
        {
            var layout = parts[i].Layout;
            if (parts[i].Mirror)
            {
                layout = Mirror(layout, width);
            }
            uint stacks = 0;
            foreach (var box in layout.Boxes)
            {
                if (box.StackId == uint.MaxValue)
                {
                    boxes.Add(box with { Y = box.Y + y });
                    continue;
                }
                uint stackId = stackBase + box.StackId;
                if (box.StackId + 1 > stacks)
                {
                    stacks = box.StackId + 1;
                }
                boxes.Add(box with { Y = box.Y + y, StackId = stackId });
            }
            stackBase += stacks;
            y += layout.Height;
            shaped += layout.ShapedWords;
        }
        return new ChapterLayout(width, y, boxes, shaped);
    }
}
