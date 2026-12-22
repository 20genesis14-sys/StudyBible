using System;
using System.Collections.Generic;
using System.Text;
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

/// <summary>One inline piece of a study verse: plain text or the zero-width position of one note marker.</summary>
public sealed record StudyVerseInlinePart(bool IsNote, string Text, int NoteIndex);

/// <summary>Display marker of a note span, following the Flutter reader: x-notes use °, footnotes use their caller or the automatic latin letters.</summary>
public static class StudyNoteMarkers
{
    // Automatic letters of the Flutter oracle (reader/chapter_renderer.dart `_fnLetters`):
    // latin without i, l, o — they read as digits or word letters.
    private static readonly char[] Letters = "abcdefghjkmnpqrstuvwxyz".ToCharArray();

    public static string Of(StudyNote note, int index)
    {
        if (note.IsXref)
        {
            return "°";
        }
        string caller = note.Caller.Trim();
        if (caller.Length > 0 && caller != "+" && caller != "*")
        {
            return caller;
        }
        return Letters[index % Letters.Length].ToString();
    }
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


    /// <summary>
    /// Inline flow of one verse with note markers at the positions of their spans. The plain-text
    /// assembly repeats Chapter.VerseTexts so the reading row and the study row carry the same words;
    /// the note positions are mapped through the same whitespace collapse and therefore survive as
    /// insertion offsets in the final text.
    /// </summary>
    public static IReadOnlyList<StudyVerseInlinePart> InlineParts(Chapter chapter, ushort verse)
    {
        if (chapter is null)
        {
            throw new ArgumentNullException(nameof(chapter));
        }
        var raw = new StringBuilder();
        var notes = new List<(int Position, int Index)>();
        ushort? current = null;
        int noteIndex = 0;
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
                    case Span.Verse verseSpan:
                        current = verseSpan.Number;
                        break;
                    case Span.Text text when current == verse:
                    {
                        if (raw.Length > 0 && raw[^1] != ' '
                            && !(text.Content.StartsWith(' ') || text.Content.StartsWith(',') || text.Content.StartsWith('.')
                                || text.Content.StartsWith(';') || text.Content.StartsWith(':') || text.Content.StartsWith('!')
                                || text.Content.StartsWith('?')))
                        {
                            raw.Append(' ');
                        }
                        raw.Append(text.Content);
                        break;
                    }
                    case Span.Note when current == verse:
                        notes.Add((raw.Length, noteIndex++));
                        break;
                }
            }
            if (current == verse && raw.Length > 0 && raw[^1] != ' ')
            {
                raw.Append(' ');
            }
        }
        string plain = TextTools.CollapseSpaces(raw.ToString());
        if (notes.Count == 0)
        {
            return plain.Length == 0
                ? Array.Empty<StudyVerseInlinePart>()
                : new[] { new StudyVerseInlinePart(false, plain, -1) };
        }
        string rawText = raw.ToString();
        var parts = new List<StudyVerseInlinePart>(notes.Count * 2 + 1);
        int cursor = 0;
        foreach (var note in notes)
        {
            int position = CollapsedPosition(rawText, note.Position);
            position = Math.Clamp(position, cursor, plain.Length);
            if (position > cursor)
            {
                parts.Add(new StudyVerseInlinePart(false, plain.Substring(cursor, position - cursor), -1));
            }
            parts.Add(new StudyVerseInlinePart(true, string.Empty, note.Index));
            cursor = position;
        }
        if (cursor < plain.Length)
        {
            parts.Add(new StudyVerseInlinePart(false, plain.Substring(cursor), -1));
        }
        return parts;
    }

    // Offset of a raw position after TextTools.CollapseSpaces. The collapse is token based: whitespace
    // runs vanish, one space is inserted between tokens unless the next token opens with punctuation.
    private static int CollapsedPosition(string raw, int position)
    {
        int i = 0;
        int output = 0;
        while (i < raw.Length)
        {
            while (i < raw.Length && char.IsWhiteSpace(raw[i]))
            {
                i++;
            }
            if (i >= raw.Length)
            {
                break;
            }
            int start = i;
            while (i < raw.Length && !char.IsWhiteSpace(raw[i]))
            {
                i++;
            }
            int end = i;
            if (position <= start)
            {
                return output;
            }
            if (output > 0 && !IsPunctuationOrCloser(raw[start]))
            {
                output++;
            }
            int length = end - start;
            if (position < end)
            {
                return output + Math.Max(0, position - start);
            }
            output += length;
            if (position == end)
            {
                return output;
            }
        }
        return output;
    }

    private static bool IsPunctuationOrCloser(char c) => c is ',' or '.' or ';' or ':' or '!' or '?' or ')' or ']' or '}' or '»' or '”' or '’';

    /// <summary>Notes of one verse, an empty set when the verse carries none.</summary>
    public static StudyVerseNotes Of(IReadOnlyDictionary<ushort, StudyVerseNotes> map, ushort verse) =>
        map is not null && map.TryGetValue(verse, out var found) ? found : StudyVerseNotes.Empty(verse);
}
