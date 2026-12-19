using System.Collections.Generic;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Oracle port of tests/it/text.rs + tokenizer w1 contract examples (ADR 0025).</summary>
public class TextTests
{
    private static Span TextSpan(string t) => new Span.Text(t, string.Empty, string.Empty);

    private static Block Para(List<Span> spans) => new() { Marker = "p", Spans = spans };

    [Fact]
    public void Verse_texts_excludes_non_verse_content()
    {
        var ch = new Chapter
        {
            Number = 3,
            Blocks =
            {
                new Block { Marker = "d", Spans = { TextSpan("Псалом Давида") } },
                new Block { Marker = "s1", Spans = { TextSpan("Заголовок раздела") } },
                Para(new List<Span>
                {
                    new Span.Verse(1),
                    TextSpan("Первый стих"),
                    new Span.Note('f', "+", "сноска", string.Empty),
                    TextSpan(", продолжение"),
                    new Span.Verse(2),
                    TextSpan("Второй стих"),
                }),
            },
        };
        var vs = ch.VerseTexts();
        Assert.Equal(3, vs.Count); // 0 — superscription, 1, 2
        Assert.Equal((0, "Псалом Давида"), (vs[0].Number, vs[0].Text));
        Assert.Equal((1, "Первый стих, продолжение"), (vs[1].Number, vs[1].Text));
        Assert.Equal((2, "Второй стих"), (vs[2].Number, vs[2].Text));
    }

    [Fact]
    public void Words_w1_contract()
    {
        // Edge punctuation stripped, inner punctuation survives, non-word tokens skipped.
        Assert.Equal(new[] { "God" }, TextTools.Words("God,"));
        Assert.Equal(new[] { "the" }, TextTools.Words("(the)"));
        Assert.Equal(new[] { "don't" }, TextTools.Words("don't"));
        Assert.Equal(new[] { "son-in-law" }, TextTools.Words("son-in-law"));
        Assert.Equal(new[] { "Maher-shalal-hash-baz" }, TextTools.Words("Maher-shalal-hash-baz"));
        Assert.Equal(new[] { "3:00" }, TextTools.Words("3:00"));
        Assert.Empty(TextTools.Words("—"));
        Assert.Empty(TextTools.Words("«"));
        Assert.Equal(new[] { "a", "b" }, TextTools.Words("a — b"));
    }

    [Fact]
    public void Collapse_spaces_contract()
    {
        Assert.Equal("a b", TextTools.CollapseSpaces("  a   b  "));
        Assert.Equal("a, b.", TextTools.CollapseSpaces("a , b ."));
        Assert.Equal("слово) ещё", TextTools.CollapseSpaces("слово ) ещё"));
    }

    [Fact]
    public void Speakable_joins_in_range_without_headings()
    {
        var ch = new Chapter
        {
            Number = 1,
            Blocks =
            {
                new Block { Marker = "d", Spans = { TextSpan("Надписание") } },
                new Block
                {
                    Marker = "p",
                    Spans =
                    {
                        new Span.Verse(1),
                        new Span.Text("Первый", string.Empty, string.Empty),
                        new Span.Verse(2),
                        new Span.Text("Второй", string.Empty, string.Empty),
                    },
                },
            },
        };
        Assert.Equal("Второй", Speech.Speakable(ch, 2, 2));
        Assert.Equal("Первый Второй", Speech.Speakable(ch, 1, 2));
        Assert.Equal("Надписание Первый Второй", Speech.Speakable(ch, 0, 2));
    }
}
