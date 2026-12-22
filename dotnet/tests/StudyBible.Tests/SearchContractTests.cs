using System.IO;
using System.Linq;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Verbatim oracle port of crates/studybible-store/tests/it/search.rs over the exact
/// Rust SRC corpus (GEN 1:1-3, 2:1). Every expected count/verse below is copied from
/// the Rust assertions, not re-derived. The embedded fts index is present and current
/// (norm_version = SearchQuery.NormVersion), so FTS-backed terms exercise the FTS5 path
/// and glob terms exercise the scan fallback — both must reproduce the same oracle.
/// </summary>
public class SearchContractTests
{
    // Oracle: crates/studybible-store/tests/it/search.rs basic_and_normalization.
    [Fact]
    public void Case_is_irrelevant_and_snippet_marks_the_hit()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var hits = FtsSearch.Search(module, "СВЕТ", 10);
            var hit = Assert.Single(hits);
            Assert.Equal(3, hit.Verse);
            Assert.Contains("[", hit.Snippet);
        }
        finally { File.Delete(path); }
    }

    // Oracle: crates/studybible-store/tests/it/search.rs basic_and_normalization —
    // two words intersect within one verse only.
    [Fact]
    public void Two_words_intersect_within_one_verse_only()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var hits = FtsSearch.Search(module, "небо землю", 10);
            var hit = Assert.Single(hits); // only 1:1 — «небо и землю»; 2:1 has «земля» without «небо»
            Assert.Equal(1, hit.Chapter);
            Assert.Equal(1, hit.Verse);
            // Words from different verses never converge into one answer.
            Assert.Empty(FtsSearch.Search(module, "начале совершены", 10));
        }
        finally { File.Delete(path); }
    }

    // Oracle: crates/studybible-store/tests/it/search.rs basic_and_normalization —
    // no match and empty queries are empty answers, not errors.
    [Fact]
    public void No_match_and_empty_query_are_empty_not_errors()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.Empty(FtsSearch.Search(module, "мамба", 10));
            Assert.Empty(FtsSearch.Search(module, "", 10));
            Assert.Empty(FtsSearch.Search(module, "   ", 10));
        }
        finally { File.Delete(path); }
    }

    // Oracle: crates/studybible-store/tests/it/search.rs operators_phrase_prefix_glob —
    // word order inside a phrase matters. OQ 112: an unclosed quote is a syntax error of
    // the boolean query syntax and answers empty instead of reading to the end.
    [Fact]
    public void Phrase_order_matters_and_unclosed_quote_is_a_syntax_error()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var hits = FtsSearch.Search(module, "\"начале сотворил\"", 10);
            var hit = Assert.Single(hits);
            Assert.Equal(1, hit.Verse);
            Assert.Empty(FtsSearch.Search(module, "\"сотворил начале\"", 10));
            Assert.Empty(FtsSearch.Search(module, "\"да будет", 10));
        }
        finally { File.Delete(path); }
    }

    // Oracle: crates/studybible-store/tests/it/search.rs operators_phrase_prefix_glob —
    // trailing-star prefix; prefix ANDed with a plain word.
    [Fact]
    public void Prefix_star_and_prefix_plus_word_and()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var hits = FtsSearch.Search(module, "свет*", 10);
            var hit = Assert.Single(hits); // «свет» twice in 1:3 — still one verse
            Assert.Equal(1, hit.Chapter);
            Assert.Equal(3, hit.Verse);
            var both = FtsSearch.Search(module, "св* стал", 10);
            Assert.Single(both);
            Assert.Equal(3, both[0].Verse);
        }
        finally { File.Delete(path); }
    }

    // Oracle: crates/studybible-store/tests/it/search.rs operators_phrase_prefix_glob —
    // single-character wildcard ? and inner-star globs.
    [Fact]
    public void Question_mark_and_inner_star_globs_match_the_rust_counts()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var one = FtsSearch.Search(module, "све?", 10);
            Assert.Single(one);
            Assert.Equal(3, one[0].Verse);
            Assert.Contains("[свет]", one[0].Snippet);
            Assert.Equal(3, FtsSearch.Search(module, "земл?", 10).Count); // «землю» 1:1, «земля» 1:2 and 2:1
            Assert.Contains(FtsSearch.Search(module, "н*е", 10), h => h.Verse == 1);
            var globAnd = FtsSearch.Search(module, "земл? совершены", 10);
            var hit = Assert.Single(globAnd);
            Assert.Equal(2, hit.Chapter);
            Assert.Empty(FtsSearch.Search(module, "кот?", 10));
        }
        finally { File.Delete(path); }
    }
}
