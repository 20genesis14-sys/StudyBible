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
