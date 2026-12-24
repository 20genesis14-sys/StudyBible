using System.Linq;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Oracle port of refs_test.dart.</summary>
public class InlineRefsTests
{
    [Fact]
    public void Russian_names_and_abbreviations()
    {
        foreach (var s in new[]
        {
            "Быт 1:1", "Бытие 1:1", "Пс 22:1", "Псалом 22:1", "Прит 3:5",
            "Ин 3:16", "Иоан 3:16", "Откр 22:21", "Деян 2:38",
        })
        {
            Assert.True(InlineRefs.FindRefs(s).Count == 1, s);
        }
        Assert.Equal("GEN", InlineRefs.FindRefs("Быт 1:1").Single().Ref.Book);
        Assert.Equal("JHN", InlineRefs.FindRefs("Ин 3:16").Single().Ref.Book);
        Assert.Equal("REV", InlineRefs.FindRefs("Откр 22:21").Single().Ref.Book);
        // The synodal full form «исаия» — the omnibox miss of docs/OPEN-QUESTIONS.md 153.
        Assert.Equal("ISA", InlineRefs.FindRefs("Исаия 53:5").Single().Ref.Book);
        Assert.Equal("ISA", QueryRefParser.BookOf("исаия"));
        Assert.Equal("ISA", QueryRefParser.BookOf("Исаия"));
    }

    [Fact]
    public void Osis_abbreviations()
    {
        var samples = new (string Input, string Book)[]
        {
            ("Gen 1:1", "GEN"), ("Ps 104:30", "PSA"), ("Isa 40:28", "ISA"), ("Matt 5:3", "MAT"),
            ("John 3:16", "JHN"), ("Rev 22:21", "REV"), ("1Sam 22:1", "1SA"), ("1Kgs 17:1", "1KI"),
            ("Song 1:1", "SNG"), ("Phlm 1:5", "PHM"), ("Jude 1:6", "JUD"),
        };
        foreach (var (input, book) in samples)
        {
            var refs = InlineRefs.FindRefs(input);
            Assert.True(refs.Count == 1, input);
            Assert.Equal(book, refs[0].Ref.Book);
        }
    }

    [Fact]
    public void Localize_refs_roundtrip()
    {
        var ru = new System.Collections.Generic.Dictionary<string, string>
        {
            ["LEV"] = "Лев", ["NUM"] = "Чис", ["DEU"] = "Втор", ["GEN"] = "Быт",
        };
        var t = InlineRefs.LocalizeRefs("Lev 23:10; Num 15:18", c => ru.TryGetValue(c, out var n) ? n : c);
        Assert.Equal(new[] { "LEV", "NUM" }, InlineRefs.FindRefs(t).Select(m => m.Ref.Book).ToArray());
    }

    [Fact]
    public void Parse_query_ref()
    {
        var r1 = InlineRefs.ParseQueryRef("Ин 3:16")!.Value;
        Assert.Equal(("JHN", 3, 16), (r1.Book, r1.Chapter, r1.Verse));

        var r2 = InlineRefs.ParseQueryRef("быт 1")!.Value;
        Assert.Equal(("GEN", 1, 1), (r2.Book, r2.Chapter, r2.Verse));

        var r3 = InlineRefs.ParseQueryRef("1кор 13:4-7")!.Value;
        Assert.Equal(("1CO", 13, 4, 7), (r3.Book, r3.Chapter, r3.Verse, r3.End));

        var r4 = InlineRefs.ParseQueryRef("john 3 16")!.Value;
        Assert.Equal(("JHN", 3, 16), (r4.Book, r4.Chapter, r4.Verse));

        var r5 = InlineRefs.ParseQueryRef("Исаия 53")!.Value;
        Assert.Equal(("ISA", 53, 1), (r5.Book, r5.Chapter, r5.Verse));

        Assert.Null(InlineRefs.ParseQueryRef("просто текст запроса"));
    }
}
