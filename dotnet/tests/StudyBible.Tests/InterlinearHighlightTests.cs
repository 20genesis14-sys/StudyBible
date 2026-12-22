// Fragment-to-pairs highlight mapping of the interlinear (OQ 36, owner decision 2026-12-22):
// a fragment touching a pair by any edge paints the whole pair in both rows, a word is always
// whole, a pair without alignment paints what exists. The mapping is pure over a laid out
// verse, so the tests lay out synthetic verses with the real composer and shaper.
using System;
using System.Collections.Generic;
using System.Linq;
using StudyBible.App.Interlinear;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

public class InterlinearHighlightTests
{
    private static InterlinearVerse GlossVerse()
    {
        // Four Greek words, each with its own gloss: the gloss pairing of the composer.
        var words = new[]
        {
            new InterlinearWord(1, "ἐν", "ἐν", "G1722", "prep", "in", AlignLang.Grk),
            new InterlinearWord(2, "ἀρχῇ", "ἀρχή", "G746", "noun", "beginning", AlignLang.Grk),
            new InterlinearWord(3, "ἦν", "εἰμί", "G2258", "verb", "was", AlignLang.Grk),
            new InterlinearWord(4, "λόγος", "λόγος", "G3056", "noun", "word", AlignLang.Grk),
        };
        return new InterlinearVerse(1, 1, string.Empty, words, Array.Empty<ModuleAlignEntry>());
    }

    private static InterlinearVerse SeparateLinesVerse()
    {
        // Originals without glosses plus a translation text: two lines, no word-level pairing.
        var words = new[]
        {
            new InterlinearWord(1, "ἐν", "ἐν", "G1722", "prep", string.Empty, AlignLang.Grk),
            new InterlinearWord(2, "ἀρχῇ", "ἀρχή", "G746", "noun", string.Empty, AlignLang.Grk),
            new InterlinearWord(3, "ἦν", "εἰμί", "G2258", "verb", string.Empty, AlignLang.Grk),
        };
        return new InterlinearVerse(1, 1, "In the beginning was the word", words, Array.Empty<ModuleAlignEntry>());
    }

    private static InterlinearVerseLayout Layout(InterlinearVerse verse) =>
        InterlinearLayout.LayoutVerse(verse, InterlinearLayoutTests.Shaper(), InterlinearLayoutTests.Options())!;

    private static List<Utf16Range> Find(string text, string exact) => Frag.Find(text, exact, string.Empty, string.Empty);

    [Fact]
    public void Gloss_pairing_lays_out_whole_pairs()
    {
        var layout = Layout(GlossVerse());
        Assert.Equal(InterlinearPairing.Gloss, layout.Pairing);
        var translation = layout.Boxes.Select((b, i) => (b, i)).Where(x => x.b.Tier == Tier.Translation).ToList();
        var originals = layout.Boxes.Select((b, i) => (b, i)).Where(x => x.b.Tier == Tier.Interlinear).ToList();
        Assert.Equal(4, translation.Count);
        Assert.Equal(4, originals.Count);
        // every gloss shares its stack with exactly one original: the pair of the owner rule
        foreach (var t in translation)
        {
            Assert.Contains(originals, o => o.b.StackId == t.b.StackId);
        }
    }

    [Fact]
    public void Fragment_inside_one_pair_paints_the_whole_pair_in_both_rows()
    {
        var layout = Layout(GlossVerse());
        var map = InterlinearHighlights.Build(layout, string.Empty);
        Assert.Equal("in beginning was word", map.Text);
        // "eginni" sits inside the gloss "beginning" — a fragment touching the pair by an edge
        var ranges = Find(map.Text, "eginni");
        Assert.NotEmpty(ranges);
        var painted = InterlinearHighlights.PaintedBoxes(layout, map, ranges);
        var tiers = painted.Select(i => layout.Boxes[i].Tier).ToList();
        // exactly two boxes: the translation word and the original word of the one pair
        Assert.Equal(2, painted.Count);
        Assert.Contains(Tier.Translation, tiers);
        Assert.Contains(Tier.Interlinear, tiers);
        var pair = painted.Select(i => layout.Boxes[i]).ToList();
        Assert.Equal("beginning", pair.First(b => b.Tier == Tier.Translation).Text);
        Assert.Equal("ἀρχῇ", pair.First(b => b.Tier == Tier.Interlinear).Text);
        Assert.Equal(pair[0].StackId, pair[1].StackId);
    }

    [Fact]
    public void Phrase_spanning_several_pairs_paints_every_pair_it_touches()
    {
        var layout = Layout(GlossVerse());
        var map = InterlinearHighlights.Build(layout, string.Empty);
        // "n beginning wa" touches three glosses by their edges: in, beginning, was
        var painted = InterlinearHighlights.PaintedBoxes(layout, map, Find(map.Text, "n beginning wa"));
        var texts = painted.Select(i => layout.Boxes[i].Text).OrderBy(t => t).ToList();
        Assert.Equal(new[] { "beginning", "in", "was", "ἀρχῇ", "ἐν", "ἦν" }, texts);
        // the untouched pair stays unpainted
        Assert.DoesNotContain(painted, i => layout.Boxes[i].Text == "word" || layout.Boxes[i].Text == "λόγος");
    }

    [Fact]
    public void Whole_word_always_paints_even_for_a_middle_fragment()
    {
        var layout = Layout(GlossVerse());
        var map = InterlinearHighlights.Build(layout, string.Empty);
        // "or" is the middle of "word": the fragment covers no edge of the box, the box paints whole
        var painted = InterlinearHighlights.PaintedBoxes(layout, map, Find(map.Text, "or"));
        var texts = painted.Select(i => layout.Boxes[i].Text).OrderBy(t => t).ToList();
        Assert.Equal(new[] { "word", "λόγος" }, texts);
    }

    [Fact]
    public void Separate_lines_pair_without_alignment_paints_what_exists()
    {
        var layout = Layout(SeparateLinesVerse());
        Assert.Equal(InterlinearPairing.SeparateLines, layout.Pairing);
        string translation = "In the beginning was the word";
        var map = InterlinearHighlights.Build(layout, translation);
        Assert.Equal(translation, map.Text);
        var painted = InterlinearHighlights.PaintedBoxes(layout, map, Find(map.Text, "beginning"));
        // the one translation word paints; no original shares its stack, so nothing else does
        Assert.Single(painted);
        var box = layout.Boxes[painted.Single()];
        Assert.Equal(Tier.Translation, box.Tier);
        Assert.Equal("beginning", box.Text);
    }

    [Fact]
    public void Separate_lines_multiword_fragment_paints_every_covered_word()
    {
        var layout = Layout(SeparateLinesVerse());
        string translation = "In the beginning was the word";
        var map = InterlinearHighlights.Build(layout, translation);
        var painted = InterlinearHighlights.PaintedBoxes(layout, map, Find(map.Text, "beginning was the"));
        var texts = painted.Select(i => layout.Boxes[i].Text).OrderBy(t => t).ToList();
        Assert.Equal(new[] { "beginning", "the", "was" }, texts);
    }

    [Fact]
    public void Whole_verse_range_paints_everything_but_the_verse_number()
    {
        var layout = Layout(GlossVerse());
        var map = InterlinearHighlights.Build(layout, string.Empty);
        var painted = InterlinearHighlights.PaintedBoxes(layout, map,
            new List<Utf16Range> { new(0, map.Text.Length) });
        Assert.Equal(8, painted.Count);
        Assert.DoesNotContain(painted, i => layout.Boxes[i].Tier == Tier.VerseNum);
    }

    [Fact]
    public void Separate_lines_ordinal_map_matches_translation_boxes()
    {
        var layout = Layout(SeparateLinesVerse());
        string translation = "In the beginning was the word";
        var map = InterlinearHighlights.Build(layout, translation);
        // every word ordinal is the box of the same text, in reading order
        Assert.Equal(6, map.Words.Count);
        for (int i = 0; i < map.Words.Count; i++)
        {
            string word = translation.Substring(map.Words[i].Start, map.Words[i].End - map.Words[i].Start);
            Assert.Equal(word, layout.Boxes[map.Boxes[i]].Text);
        }
    }

    [Fact]
    public void Gloss_pairing_resolves_a_real_selector_exact_only_and_paints_the_pairs()
    {
        // The selector a real write stores (UserEntries.PlanHighlightFrag): exact re-anchored
        // verbatim with a 30-character pre/post window of the reading translation. That context
        // is translation wording — it can never match the joined gloss row — so the gloss
        // pairing resolves exact-only and the pairs of the covered glosses still paint.
        var layout = Layout(GlossVerse());
        var map = InterlinearHighlights.Build(layout, string.Empty);
        string readingTranslation = "In the beginning was the Word";
        string? frag = UserEntries.PlanHighlightFrag(readingTranslation, "beginning was", out bool wholeVerse);
        Assert.False(wholeVerse);
        Assert.NotNull(frag);
        var selector = UserEntries.FragParse(frag)!.Value;
        Assert.NotEmpty(selector.Pre);
        Assert.NotEmpty(selector.Post);
        // the context really is foreign to the gloss row: requiring it would match nothing
        Assert.Empty(Frag.Find(map.Text, selector.Exact, selector.Pre, selector.Post));

        var ranges = InterlinearHighlights.Resolve(map, frag);
        Assert.NotEmpty(ranges);
        var painted = InterlinearHighlights.PaintedBoxes(layout, map, ranges);
        var texts = painted.Select(i => layout.Boxes[i].Text).OrderBy(t => t).ToList();
        Assert.Equal(new[] { "beginning", "was", "ἀρχῇ", "ἦν" }, texts);
    }

    [Fact]
    public void Separate_lines_resolve_keeps_the_selector_context()
    {
        // The lookup text of a separate-lines verse is the very translation the selector was
        // written from, so the pre/post disambiguates an exact that occurs twice: only the
        // occurrence the context marks paints. Exact-only resolution would paint both.
        string translation = "one beginning two beginning three end";
        var originals = new[]
        {
            new InterlinearWord(1, "ἐν", "ἐν", "G1722", "prep", string.Empty, AlignLang.Grk),
        };
        var verse = new InterlinearVerse(1, 1, translation, originals, Array.Empty<ModuleAlignEntry>());
        var layout = Layout(verse);
        var map = InterlinearHighlights.Build(layout, translation);
        Assert.False(map.ExactOnly, "word count matches the row: no row-text fallback");
        Assert.Equal(2, Frag.Find(translation, "beginning", string.Empty, string.Empty).Count);

        string frag = UserEntries.FragJson("beginning", "two", "three");
        var ranges = InterlinearHighlights.Resolve(map, frag);
        Assert.Single(ranges);
        string hit = translation.Substring(ranges[0].Start, ranges[0].End - ranges[0].Start);
        Assert.Equal("beginning", hit);
        Assert.Equal(translation.IndexOf("beginning", 5, StringComparison.Ordinal), ranges[0].Start);
    }

    [Fact]
    public void WordsWithOffsets_glues_lone_punctuation_to_the_word_before_it()
    {
        string text = "light , and darkness .";
        var words = InterlinearHighlights.WordsWithOffsets(text);
        var parts = words.Select(w => text.Substring(w.Start, w.End - w.Start)).ToList();
        Assert.Equal(new[] { "light ,", "and", "darkness ." }, parts);
    }

    [Fact]
    public void Overlapping_fragments_keep_the_first_colour_and_drop_the_tail_whole()
    {
        // The rule of the text rows: spans sort by their start, a span that opens inside an
        // earlier one drops whole — even the part reaching past it never paints.
        var layout = Layout(GlossVerse());
        var map = InterlinearHighlights.Build(layout, string.Empty);
        var first = Find(map.Text, "in beginning").Single();
        var overlapping = Find(map.Text, "beginning was").Single(); // opens inside the first
        var separate = Find(map.Text, "word").Single();
        Assert.True(overlapping.Start > first.Start && overlapping.Start < first.End, "the second span really opens inside the first");
        Assert.True(overlapping.End > first.End, "and its tail reaches past it");

        var spans = new List<(Utf16Range Range, string Tag)>
        {
            (overlapping, "second"),
            (separate, "third"),
            (first, "first"),
        };
        var kept = InterlinearHighlights.FirstColourSpans(spans);
        Assert.Equal(new[] { "first", "third" }, kept.Select(s => s.Tag).ToList());

        // the surviving spans paint their pairs: "was" stays unpainted — only the dropped
        // tail of the overlapping fragment ever covered it
        var painted = new HashSet<int>();
        foreach (var (range, _) in kept)
        {
            painted.UnionWith(InterlinearHighlights.PaintedBoxes(layout, map, new[] { range }));
        }
        var texts = painted.Select(i => layout.Boxes[i].Text).ToList();
        Assert.Equal(6, painted.Count);
        Assert.Contains("beginning", texts);
        Assert.Contains("in", texts);
        Assert.Contains("word", texts);
        Assert.Contains("ἀρχῇ", texts);
        Assert.Contains("ἐν", texts);
        Assert.Contains("λόγος", texts);
        Assert.DoesNotContain("was", texts);
        Assert.DoesNotContain("ἦν", texts);
    }
}
