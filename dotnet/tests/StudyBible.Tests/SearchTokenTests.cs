using System.Collections.Generic;
using System.Text.RegularExpressions;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Tokenization law for the hand-scanned <c>NormTokens</c>/<c>ScanMatch</c> (f05ce4b):
/// they must yield exactly what the <c>[\p{L}\p{N}]+</c> regex they replaced yielded.
/// .NET regex is char-based, so the set is L ∪ Nd ∪ Nl ∪ No (½ ² Ⅸ ① ٠ are token
/// chars), while astral letters — surrogate halves, category Cs — are not.
/// </summary>
public class SearchTokenTests
{
    private static readonly Regex Oracle = new("[\\p{L}\\p{N}]+", RegexOptions.Compiled);

    private static List<string> RegexTokens(string s)
    {
        var result = new List<string>();
        foreach (Match m in Oracle.Matches(s))
        {
            result.Add(m.Value);
        }
        return result;
    }

    public static TheoryData<string> Corpus => new()
    {
        "",
        "   ",
        "свет. стал",
        "½ ² ⅓ Ⅸ Ⅰ",
        "①②",
        "²³",
        "¹x",
        "x² y³",
        "ⅨⅫ①②½",
        "٠١٢",
        "١٢٣abc٢³",
        "свет½тьма",
        "abc𐐀def",
        "𐐀 𐒰",
        "𪚥x",
        "a𪚥b ² Ⅸ ① 𐐀",
        "𐐀½①x",
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public void NormTokens_match_the_letter_and_number_regex(string input)
    {
        Assert.Equal(RegexTokens(input), SearchQuery.NormTokens(input));
    }

    [Fact]
    public void Number_letters_and_other_numbers_are_token_chars()
    {
        Assert.Equal(new[] { "½", "²", "⅓", "Ⅸ", "Ⅰ" }, SearchQuery.NormTokens("½ ² ⅓ Ⅸ Ⅰ"));
        Assert.Equal(new[] { "①②" }, SearchQuery.NormTokens("①②"));
        Assert.Equal(new[] { "²³" }, SearchQuery.NormTokens("²³"));
        Assert.Equal(new[] { "¹x" }, SearchQuery.NormTokens("¹x"));
    }

    [Fact]
    public void Astral_letters_stay_outside_tokens_as_with_the_old_regex()
    {
        Assert.Equal(new[] { "abc", "def" }, SearchQuery.NormTokens("abc𐐀def"));
        Assert.Empty(SearchQuery.NormTokens("𐐀 𐒰"));
        Assert.Equal(new[] { "x" }, SearchQuery.NormTokens("𪚥x"));
    }

    [Fact]
    public void ScanMatch_splits_tokens_by_the_same_law()
    {
        Assert.Equal("[abc] def", Scan("abc𐐀def", SearchTermKind.Word, "abc"));
        Assert.Null(Scan("abc𐐀def", SearchTermKind.Word, "abc𐐀def"));
        Assert.Equal("[①②]", Scan("①②", SearchTermKind.Word, "①②"));
        Assert.Null(Scan("①②", SearchTermKind.Word, "①"));
        Assert.Equal("x² [y³]", Scan("x² y³", SearchTermKind.Word, "y³"));
    }

    [Fact]
    public void Phrase_query_tokens_hold_number_letters_and_drop_astral_letters()
    {
        Assert.Equal(
            new SearchTerm(SearchTermKind.Phrase, "½ ²"),
            Assert.Single(SearchQuery.Parse("\"½ ²\"")));
        Assert.Equal(
            new SearchTerm(SearchTermKind.Phrase, "abc def"),
            Assert.Single(SearchQuery.Parse("\"abc𐐀def\"")));
    }

    private static string? Scan(string norm, SearchTermKind kind, string value) =>
        SearchQuery.ScanMatch(norm, new List<SearchTerm> { new(kind, value) });
}
