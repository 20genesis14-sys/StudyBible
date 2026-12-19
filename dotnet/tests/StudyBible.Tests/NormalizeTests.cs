using System.Linq;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Oracle port of search_norm_test.dart (examples mirror the Rust for_search oracle).</summary>
public class NormalizeTests
{
    [Fact]
    public void Case_yo_and_pre_reform_letters()
    {
        Assert.Equal("иегова", Normalize.ForSearch("ИЕГОВА"));
        Assert.Equal("елка елка", Normalize.ForSearch("Ёлка ЁЛКА"));
        Assert.Equal("вечный исповедую феодосии", Normalize.ForSearch("вѣчный ісповѣдую ѳеодосіи"));
        // «й» does not merge with «и».
        Assert.Equal("мой мои", Normalize.ForSearch("мой мои"));
    }

    [Fact]
    public void Hebrew_final_forms_maqaf_and_sigma()
    {
        // Final forms → plain letters; maqaf → space; final sigma → σ.
        Assert.Equal("את", Normalize.ForSearch("את"));
        // Final mem ם → plain mem מ (the point of the rule).
        Assert.Equal("מלכימ", Normalize.ForSearch("מלכים"));
        Assert.Equal("בראשית ברא", Normalize.ForSearch("בראשית־ברא"));
        // Final sigma ς → plain σ: the output ends in U+03C3, not U+03C2.
        Assert.Equal("λογοσ", Normalize.ForSearch("λόγος"));
        Assert.Equal("θεοσ", Normalize.ForSearch("θεός"));
    }

    [Fact]
    public void Combining_marks_and_soft_hyphens_removed()
    {
        Assert.Equal("в начале", Normalize.ForSearch("в нача́ле"));
        Assert.Equal("надпись", Normalize.ForSearch("над\u00ADпись"));
    }

    [Fact]
    public void Parse_search_query_operators()
    {
        var t1 = SearchQuery.Parse("свет земл*");
        Assert.Equal(new[]
        {
            new SearchTerm(SearchTermKind.Word, "свет"),
            new SearchTerm(SearchTermKind.Prefix, "земл"),
        }, t1.ToArray());

        var t2 = SearchQuery.Parse("\"да будет\" све?");
        Assert.Equal(new[]
        {
            new SearchTerm(SearchTermKind.Phrase, "да будет"),
            new SearchTerm(SearchTermKind.Glob, "све?"),
        }, t2.ToArray());

        // Inner * — glob, not prefix.
        Assert.Equal(new[] { new SearchTerm(SearchTermKind.Glob, "н*е") }, SearchQuery.Parse("н*е").ToArray());
        // Unclosed quote — phrase to the end.
        Assert.Equal(new[] { new SearchTerm(SearchTermKind.Phrase, "да будет") }, SearchQuery.Parse("\"да будет").ToArray());
        // Phrase punctuation is tokenized.
        Assert.Equal(new[] { new SearchTerm(SearchTermKind.Phrase, "сказал бог") }, SearchQuery.Parse("\"сказал Бог:\"").ToArray());
        Assert.Empty(SearchQuery.Parse("   "));
    }

    [Fact]
    public void Glob_word_matcher()
    {
        Assert.True(SearchQuery.GlobWord("све?", "свет"));
        Assert.True(SearchQuery.GlobWord("н*е", "небе"));
        Assert.False(SearchQuery.GlobWord("н*е", "небо"));
        Assert.True(SearchQuery.GlobWord("*", "любое"));
    }

    [Fact]
    public void Scan_match_snippet()
    {
        var terms = SearchQuery.Parse("свет");
        Assert.Equal("в начале было слово и [свет] зажегся",
            SearchQuery.ScanMatch("в начале было слово и свет зажегся", terms));
        Assert.Null(SearchQuery.ScanMatch("тьма была над бездною", terms));
    }
}
