using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>One footnote or cross-reference note of a verse as the Study panel shows it.</summary>
public sealed record StudyNote(char Kind, string Caller, string Content)
{
    /// <summary>Marker of a footnote span (<c>\\f</c> in USFM).</summary>
    public const char FootnoteKind = 'f';

    /// <summary>Marker of a cross-reference span (<c>\\x</c> in USFM).</summary>
    public const char XrefKind = 'x';

    public bool IsFootnote => Kind == FootnoteKind;

    public bool IsXref => Kind == XrefKind;

    /// <summary>Badge text of the card: the note caller when the module carries one, else "*".</summary>
    public string Badge => Caller.Length > 0 ? Caller : "*";

    /// <summary>Note body with the module's own line breaks kept and runs of spaces collapsed.</summary>
    public string Text => TextTools.CollapseSpaces(Content.Replace('\n', ' '));
}

/// <summary>Notes attached to one verse, in module order.</summary>
public sealed record StudyVerseNotes(ushort Verse, IReadOnlyList<StudyNote> Notes)
{
    public static StudyVerseNotes Empty(ushort verse) => new(verse, Array.Empty<StudyNote>());

    public bool IsEmpty => Notes.Count == 0;

    /// <summary>Badges of every note of the verse, in order — the markers the feed appends to the text.</summary>
    public IReadOnlyList<string> Badges
    {
        get
        {
            var list = new List<string>(Notes.Count);
            foreach (var note in Notes)
            {
                list.Add(note.Badge);
            }
            return list;
        }
    }
}

/// <summary>
/// Footnote layer of the Study mode (Stage 3 M5): walks the chapter blocks the way
/// <see cref="Chapter.VerseTexts"/> does and keeps, per verse, the note spans the reading
/// feed drops (Stage 3 M4). A note belongs to the verse its span follows in the block; notes
/// inside a heading block are dropped together with the heading, which carries no verse.
/// </summary>
public static class StudyChapterNotes
{
    /// <summary>Notes of every verse of a chapter, keyed by verse number (verse 0 is the superscription).</summary>
    public static Dictionary<ushort, StudyVerseNotes> Map(Chapter chapter)
    {
        if (chapter is null)
        {
            throw new ArgumentNullException(nameof(chapter));
        }
        var map = new Dictionary<ushort, StudyVerseNotes>();
        var byVerse = new Dictionary<ushort, List<StudyNote>>();
        ushort? current = null;
        foreach (var block in chapter.Blocks)
        {
            var kind = block.Kind;
            if (kind == BlockKind.Heading)
            {
                continue;
            }
            if (kind == BlockKind.Superscription && current is null)
            {
                current = 0;
            }
            foreach (var span in block.Spans)
            {
                switch (span)
                {
                    case Span.Verse verse:
                        current = verse.Number;
                        break;
                    case Span.Note note when current is not null:
                    {
                        if (!byVerse.TryGetValue(current.Value, out var list))
                        {
                            list = new List<StudyNote>();
                            byVerse[current.Value] = list;
                        }
                        list.Add(new StudyNote(note.KindChar, note.Caller ?? string.Empty, note.Content ?? string.Empty));
                        break;
                    }
                }
            }
        }
        foreach (var pair in byVerse)
        {
            map[pair.Key] = new StudyVerseNotes(pair.Key, pair.Value);
        }
        return map;
    }

    /// <summary>Notes of one verse, an empty set when the verse carries none.</summary>
    public static StudyVerseNotes Of(IReadOnlyDictionary<ushort, StudyVerseNotes> map, ushort verse) =>
        map is not null && map.TryGetValue(verse, out var found) ? found : StudyVerseNotes.Empty(verse);
}
