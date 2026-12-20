// One verse of the interlinear laid out (Stage 3 M6): the tier composer stays the single
// source of geometry, this layer feeds it a one-verse book built from the feed and mirrors
// the result for a right-to-left (Hebrew) verse. Nothing is laid out per chapter: the
// caller lays out the verses the virtualizer actually shows.
using System;
using System.Collections.Generic;
using StudyBible.App.Interlinear;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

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

/// <summary>A laid out verse: the tier composer boxes plus the direction its line reads in.</summary>
public sealed record InterlinearVerseLayout(ChapterLayout Layout, bool RightToLeft)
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

    /// <summary>
    /// Lay out one verse. The composer lays out a whole book chapter, so the verse is handed
    /// to it as a single-verse book: geometry, pairing and line breaking stay the composer's.
    /// </summary>
    public static InterlinearVerseLayout? LayoutVerse(
        InterlinearVerse verse, ITextShaper shaper, InterlinearLayoutOptions options)
    {
        ArgumentNullException.ThrowIfNull(verse);
        ArgumentNullException.ThrowIfNull(shaper);
        ArgumentNullException.ThrowIfNull(options);
        var book = VerseBook(verse);
        var layout = TierComposer.LayoutChapter(book, verse.Chapter, shaper, options.ToConfig());
        if (layout is null)
        {
            return null;
        }
        bool rtl = options.MirrorRtl && verse.RightToLeft;
        if (rtl)
        {
            layout = Mirror(layout, options.Width);
        }
        return new InterlinearVerseLayout(layout, rtl);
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
    /// Single-verse book for the composer: translation words are the words of the verse
    /// text, originals are the tokens, paired in order inside one align unit (the composer
    /// clusters surplus originals on the last pair and leaves surplus translation words
    /// without interlinear). A verse without translation text gives every original word its
    /// own unit, so a long verse still breaks between words.
    /// </summary>
    public static UsfmBook VerseBook(InterlinearVerse verse)
    {
        ArgumentNullException.ThrowIfNull(verse);
        var book = new UsfmBook();
        var unit = new AlignUnit();
        foreach (string word in TranslationWords(verse.Translation))
        {
            uint id = (uint)book.Tokens.Count;
            book.Tokens.Add(new Token(id, word, AlignLang.Ru, string.Empty, string.Empty, string.Empty,
                verse.Chapter, verse.Verse, IsOriginal: false));
            unit.Translations.Add(id);
        }
        if (unit.Translations.Count > 0)
        {
            var aligned = new AlignVerse { Chapter = verse.Chapter, Verse = verse.Verse };
            aligned.Units.Add(unit);
            foreach (var word in verse.Words)
            {
                uint id = (uint)book.Tokens.Count;
                book.Tokens.Add(new Token(id, word.Surface, word.Lang, word.Strong, word.Lemma,
                    word.Morph, verse.Chapter, verse.Verse, IsOriginal: true));
                unit.Originals.Add(id);
                aligned.Tokens.Add(id);
            }
            book.Chapters.Add((verse.Chapter, new List<AlignVerse> { aligned }));
            return book;
        }
        var alignVerse = new AlignVerse { Chapter = verse.Chapter, Verse = verse.Verse };
        foreach (var word in verse.Words)
        {
            uint id = (uint)book.Tokens.Count;
            book.Tokens.Add(new Token(id, word.Surface, word.Lang, word.Strong, word.Lemma,
                word.Morph, verse.Chapter, verse.Verse, IsOriginal: true));
            var single = new AlignUnit();
            single.Originals.Add(id);
            alignVerse.Units.Add(single);
            alignVerse.Tokens.Add(id);
        }
        if (alignVerse.Units.Count > 0)
        {
            book.Chapters.Add((verse.Chapter, new List<AlignVerse> { alignVerse }));
        }
        return book;
    }

    /// <summary>
    /// Words of a translation verse text. Whitespace splits the words; punctuation standing
    /// alone glues to the word before it, so "Бог , свет" lays out as two words, not three.
    /// </summary>
    public static List<string> TranslationWords(string text)
    {
        var words = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return words;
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
            string word = text.Substring(start, i - start);
            if (words.Count > 0 && IsPunctuationOnly(word))
            {
                words[^1] += word;
            }
            else
            {
                words.Add(word);
            }
        }
        return words;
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

    /// <summary>
    /// Mirror a right-to-left layout: every box keeps its line and its stack but flips to
    /// the other side of the line, so the first word of the verse ends up on the right and
    /// a translation word stays over the original word it is paired with.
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
}
