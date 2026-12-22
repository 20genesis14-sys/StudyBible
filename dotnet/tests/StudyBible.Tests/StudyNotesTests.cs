using System;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Footnote layer of Stage 3 M5: the notes the reading feed drops come back per verse, both
/// from a synthetic chapter (note span before and after the verse text, notes of a heading
/// block dropped with the heading) and from a real module that carries footnotes
/// (nwtsty-ru, Genesis 2 — 25 verses with f-notes and x-notes and Cyrillic callers).
/// </summary>
public class StudyNotesTests
{
    private static Chapter SampleChapter() => new()
    {
        Number = 2,
        Blocks =
        {
            new Block
            {
                Marker = "p",
                Spans =
                {
                    new Span.Verse(1),
                    new Span.Text("First", string.Empty, string.Empty),
                    new Span.Note('f', "a", "  first   footnote\nbody ", string.Empty),
                    new Span.Text("verse", string.Empty, string.Empty),
                    new Span.Note('x', string.Empty, "Gen 1:1", string.Empty),
                },
            },
            new Block
            {
                Marker = "s1",
                Spans =
                {
                    new Span.Text("Section heading", string.Empty, string.Empty),
                    new Span.Note('f', "b", "heading note", string.Empty),
                },
            },
            new Block
            {
                Marker = "q1",
                Spans = { new Span.Verse(2), new Span.Text("Second", string.Empty, string.Empty) },
            },
        },
    };

    [Fact]
    public void Notes_land_on_the_verse_of_their_span_and_nowhere_else()
    {
        var map = StudyChapterNotes.Map(SampleChapter());

        Assert.Equal(new ushort[] { 1 }, map.Keys.OrderBy(k => k).ToArray());
        var one = StudyChapterNotes.Of(map, 1);
        Assert.Equal(2, one.Notes.Count);
        Assert.True(one.Notes[0].IsFootnote);
        Assert.False(one.Notes[0].IsXref);
        Assert.Equal("a", one.Notes[0].Badge);
        // Line breaks collapse into single spaces: the card shows one paragraph.
        Assert.Equal("first footnote body", one.Notes[0].Text);
        Assert.True(one.Notes[1].IsXref);
        // A note without a caller still gets a badge to print.
        Assert.Equal("*", one.Notes[1].Badge);
        Assert.Equal(new[] { "a", "*" }, one.Badges.ToArray());

        // The heading block carries no verse, so its note never reaches the panel.
        Assert.True(StudyChapterNotes.Of(map, 2).IsEmpty);
        Assert.Empty(StudyChapterNotes.Of(new System.Collections.Generic.Dictionary<ushort, StudyVerseNotes>(), 7).Notes);
    }

    [Fact]
    public void Notes_are_exactly_what_the_reading_feed_drops()
    {
        var chapter = SampleChapter();
        var rows = ChapterReadingFeed.Build(chapter);
        var notes = StudyChapterNotes.Map(chapter);

        Assert.Contains(rows, r => r.Text == "First verse");
        Assert.DoesNotContain(rows, r => r.Text.Contains("footnote", StringComparison.Ordinal));
        Assert.Equal("first footnote body", StudyChapterNotes.Of(notes, 1).Notes[0].Text);
    }

    [Fact]
    public void Inline_parts_keep_the_reading_text_and_place_notes_at_their_spans()
    {
        var chapter = SampleChapter();
        var parts = StudyChapterNotes.InlineParts(chapter, 1);
        string plain = string.Concat(parts.Where(p => !p.IsNote).Select(p => p.Text));

        Assert.Equal("First verse", plain);
        Assert.Equal(2, parts.Count(p => p.IsNote));
        Assert.Equal(new[] { 0, 1 }, parts.Where(p => p.IsNote).Select(p => p.NoteIndex).ToArray());
        // The first note follows "First" before the continuation "verse" instead of riding at the end.
        int first = parts.ToList().FindIndex(p => p.IsNote && p.NoteIndex == 0);
        Assert.True(first > 0);
        Assert.Equal("First", parts[first - 1].Text);
    }

    [Fact]
    public void Marker_glyphs_follow_the_flutter_reader()
    {
        Assert.Equal("°", StudyNoteMarkers.Of(new StudyNote('x', string.Empty, string.Empty), 0));
        // Automatic letters are the latin alphabet of the oracle (_fnLetters, no i/l/o).
        Assert.Equal("a", StudyNoteMarkers.Of(new StudyNote('f', string.Empty, string.Empty), 0));
        Assert.Equal("b", StudyNoteMarkers.Of(new StudyNote('f', "+", string.Empty), 1));
        Assert.Equal("c", StudyNoteMarkers.Of(new StudyNote('f', "*", string.Empty), 2));
        // A real caller of the module always wins over the automatic letter.
        Assert.Equal("в", StudyNoteMarkers.Of(new StudyNote('f', "в", string.Empty), 0));
    }

    [Fact]
    public void A_real_footnote_module_fills_the_footnote_tab()
    {
        AwAuiTestData.RequireDataDirectory();
        var path = AwAuiTestData.ModuleFile("nwtsty-ru.sbz");
        AwAuiTestData.Require(path, "module nwtsty-ru.sbz");
        using var module = ModuleReader.Open(path!, null);

        var chapter = module.ReadChapter("GEN", 2)!;
        var map = StudyChapterNotes.Map(chapter);
        var rows = ChapterReadingFeed.Build(chapter);

        // Genesis 2 of the Russian study edition carries footnotes on many verses, in the
        // Cyrillic callers the module itself ships (а, б, в…).
        Assert.True(map.Count >= 10, "nwtsty-ru GEN 2 carries footnotes on at least 10 verses, got " + map.Count);
        var v24 = StudyChapterNotes.Of(map, 24);
        Assert.True(v24.Notes.Count >= 2, "GEN 2:24 carries more than one note, got " + v24.Notes.Count);
        Assert.Contains(v24.Notes, n => n.IsFootnote && n.Text.Length > 0);
        Assert.Contains(v24.Notes, n => n.IsXref);
        Assert.All(v24.Badges, b => Assert.False(string.IsNullOrWhiteSpace(b)));
        Assert.Contains(v24.Notes, n => !string.IsNullOrWhiteSpace(n.Badge) && n.Badge != "*");

        // The reading feed still shows the plain verse text — no note body leaks into it.
        var verse24 = rows.Single(r => r.Kind == ReadingRowKind.Verse && r.Verse == 24).Text;
        Assert.False(string.IsNullOrWhiteSpace(verse24));
        foreach (var note in v24.Notes)
        {
            Assert.DoesNotContain(note.Text, verse24);
        }

        var inline24 = StudyChapterNotes.InlineParts(chapter, 24);
        Assert.Equal(verse24, string.Concat(inline24.Where(p => !p.IsNote).Select(p => p.Text)));
        Assert.Equal(v24.Notes.Count, inline24.Count(p => p.IsNote));

        // Notes of the module come with references the panel tints through InlineRefs.
        var xrefs = v24.Notes.Where(n => n.IsXref).Select(n => n.Text).ToList();
        Assert.Contains(xrefs, t => InlineRefs.FindRefs(t).Count > 0);
    }
}
