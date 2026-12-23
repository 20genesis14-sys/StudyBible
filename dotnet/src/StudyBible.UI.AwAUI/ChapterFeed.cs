using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>Kind of one row of the chapter feed the reading screen virtualizes.</summary>
public enum ReadingRowKind
{
    /// <summary>Chapter heading row: the book name and "Chapter N", scrolled with the text.</summary>
    ChapterHeading,

    /// <summary>One verse: its number and plain text (verse 0 is the psalm superscription).</summary>
    Verse,
}

/// <summary>
/// One row of the reading screen feed (Stage 3 M4): a chapter heading or one verse of the
/// reading layer. The text comes from <see cref="Chapter.VerseTexts"/>, which already merges
/// split spans, drops notes and headings and collapses spaces, so the layout never walks
/// blocks or spans itself.
/// </summary>
public sealed record ReadingRow(ReadingRowKind Kind, ushort Verse, string Text);

/// <summary>
/// Builds the row list of a chapter for the reading screen (Stage 3 M4): row 0 is the
/// chapter heading, the rest are the verses in chapter order. The reading text is plain
/// verse text — notes and headings stay out until the Study mode (M5) layers them back in.
/// </summary>
public static class ChapterReadingFeed
{
    /// <summary>Row height assumed by the virtualizer until a row has been measured once.</summary>
    public const double EstimatedRowHeight = 140;

    /// <summary>
    /// Per-row height estimate of the plain reading feed for ItemsRepeater.EstimateItemSize:
    /// the constant above prices every verse the same, but a verse is one to six lines of the
    /// 19px/1.5 reading text inside the 720px column — scaling by the text length puts the
    /// first GetOffsetForIndex of a far seek within a row or two of the measured truth, so the
    /// correction pass settles in one step. The geometry mirrors ShellStyles .sb-verse
    /// (padding 6+6, number column 24 + gap 10 inside the min(viewport - 96, 720) measure).
    /// </summary>
    public static double EstimateRowHeight(ReadingRow row, double viewportWidth, double fontScale, bool interlinear = false)
    {
        if (row.Kind == ReadingRowKind.ChapterHeading)
        {
            return 120;
        }
        double fontSize = 19 * Math.Max(0.5, fontScale);
        double lineHeight = fontSize * 1.5;
        double measure = Math.Min(Math.Max(200, viewportWidth) - 96, 720) - 34;
        // Cyrillic serif lowercase runs narrow: the measured PSA 118 rows price at ~2.9 lines
        // where 0.48 guessed 3.5 — 0.42 matches the reading fonts the shell embeds.
        double charsPerLine = Math.Max(8, measure / (fontSize * 0.42));
        int lines = Math.Max(1, (int)Math.Ceiling(row.Text.Trim().Length / charsPerLine));
        if (!interlinear)
        {
            return 12 + lines * lineHeight;
        }
        // Interlinear rows stack the gloss under every word, so one flow line prices at ~2.9
        // text lines and the words run wider (0.85 of the plain chars-per-line): calibrated on
        // the measured PSA 118 rows — a one-line verse of ~60 chars measures 95 px, where the
        // constant 130 overshot by a third and the far seek needed four reprice jumps.
        double interlinearCharsPerLine = Math.Max(6, charsPerLine * 0.85);
        int interlinearLines = Math.Max(1, (int)Math.Ceiling(row.Text.Trim().Length / interlinearCharsPerLine));
        return 12 + interlinearLines * lineHeight * 2.9;
    }

    /// <summary>Rows of one chapter: the heading first, then every verse the chapter carries.</summary>
    public static List<ReadingRow> Build(Chapter chapter)
    {
        if (chapter is null)
        {
            throw new ArgumentNullException(nameof(chapter));
        }
        var rows = new List<ReadingRow>(chapter.Blocks.Count * 2 + 2)
        {
            new ReadingRow(ReadingRowKind.ChapterHeading, 0, string.Empty),
        };
        foreach (var (number, text) in chapter.VerseTexts())
        {
            rows.Add(new ReadingRow(ReadingRowKind.Verse, number, text));
        }
        return rows;
    }

    /// <summary>Stable virtualizer key of a row: the heading is -1, verses keep their number.</summary>
    public static int KeyOf(ReadingRow row) =>
        row.Kind == ReadingRowKind.ChapterHeading ? -1 : row.Verse;
}
