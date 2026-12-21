using System.Linq;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Stage 4 M2 search screen contract: the omnibox reference parser (port of refs.dart
/// parseQueryRef), the Strong-number detection (port of lexicon.dart normalizeStrong),
/// the canon-scope filtering, the snippet highlight splitting, the notes scan and the
/// service-level search over synthetic and real modules.
/// </summary>
public class SearchScreenTests
{
    [Theory]
    [InlineData("Ин 3:16", "JHN", 3, 16, 16)]
    [InlineData("ин 3 16", "JHN", 3, 16, 16)]
    [InlineData("Быт 1", "GEN", 1, 1, 1)]
    [InlineData("1Кор 13:4-7", "1CO", 13, 4, 7)]
    [InlineData("John 3:16", "JHN", 3, 16, 16)]
    [InlineData("JHN 3:16", "JHN", 3, 16, 16)]
    [InlineData("Ps 22:1", "PSA", 22, 1, 1)]
    [InlineData("1 Кор 15:45", "1CO", 15, 45, 45)]
    [InlineData("Откр 1:8", "REV", 1, 8, 8)]
    [InlineData("  Мф 5:3  ", "MAT", 5, 3, 3)]
    [InlineData("Быт 1:1a", "GEN", 1, 1, 1)]
    [InlineData("ин 3:16-18", "JHN", 3, 16, 18)]
    public void Omnibox_parses_references_of_every_supported_shape(string query, string book, int chapter, int verse, int end)
    {
        var parsed = QueryRefParser.Parse(query);
        Assert.NotNull(parsed);
        Assert.Equal(book, parsed.Value.Book);
        Assert.Equal(chapter, parsed.Value.Chapter);
        Assert.Equal(verse, parsed.Value.Verse);
        Assert.Equal(end, parsed.Value.VerseEnd);
    }

    [Theory]
    [InlineData("свет")]
    [InlineData("G3056")]
    [InlineData("свет тьма")]
    [InlineData("\"был свет\"")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ин 3:16 свет")]
    [InlineData("3:16")]
    [InlineData("свет*")]
    public void Omnibox_rejects_plain_queries_and_strong_numbers(string query)
    {
        Assert.Null(QueryRefParser.Parse(query));
    }

    [Theory]
    [InlineData("G3056", "G3056")]
    [InlineData("h29", "H29")]
    [InlineData("H0029", "H29")]
    [InlineData("H29G", "H0029G")]
    [InlineData("G15100", "G1510")]
    [InlineData("H2148v", "H2148v")]
    public void Strong_numbers_normalize_like_the_oracle(string raw, string expected)
    {
        Assert.Equal(expected, SearchUiService.NormalizeStrong(raw));
    }

    [Theory]
    [InlineData("свет")]
    [InlineData("X3056")]
    [InlineData("G")]
    [InlineData("G3056AB")]
    public void Non_strong_tokens_are_rejected(string raw)
    {
        Assert.Null(SearchUiService.NormalizeStrong(raw));
    }

    [Fact]
    public void Direct_strong_requires_a_single_token_like_the_oracle()
    {
        Assert.Equal("G3056", SearchUiService.DirectStrong("G3056"));
        Assert.Equal("G3056", SearchUiService.DirectStrong("  g3056  "));
        Assert.Null(SearchUiService.DirectStrong("H1254 H853"));
        Assert.Null(SearchUiService.DirectStrong("свет"));
        Assert.Null(SearchUiService.DirectStrong(""));
    }

    [Theory]
    [InlineData("GEN", SearchScope.All, true)]
    [InlineData("GEN", SearchScope.OldTestament, true)]
    [InlineData("GEN", SearchScope.NewTestament, false)]
    [InlineData("MAL", SearchScope.OldTestament, true)]
    [InlineData("MAT", SearchScope.NewTestament, true)]
    [InlineData("REV", SearchScope.NewTestament, true)]
    [InlineData("MAT", SearchScope.OldTestament, false)]
    [InlineData("ZZZ", SearchScope.OldTestament, false)]
    [InlineData("ZZZ", SearchScope.NewTestament, false)]
    [InlineData("ZZZ", SearchScope.All, true)]
    public void Scope_filtering_follows_the_canon_sections(string book, SearchScope scope, bool expected)
    {
        Assert.Equal(expected, SearchUiService.MatchesScope(book, scope, "JHN"));
    }

    [Fact]
    public void This_book_scope_matches_only_the_current_book()
    {
        Assert.True(SearchUiService.MatchesScope("JHN", SearchScope.ThisBook, "JHN"));
        Assert.False(SearchUiService.MatchesScope("MAT", SearchScope.ThisBook, "JHN"));
    }

    [Fact]
    public void Snippet_runs_split_matches_at_the_brackets()
    {
        var runs = SearchUiService.SnippetRuns("и сказал бог: да будет [свет]. и стал [свет]");
        Assert.Equal(4, runs.Count);
        Assert.Equal(("и сказал бог: да будет ", false), runs[0]);
        Assert.Equal(("свет", true), runs[1]);
        Assert.Equal((". и стал ", false), runs[2]);
        Assert.Equal(("свет", true), runs[3]);
        Assert.Empty(SearchUiService.SnippetRuns(""));
        var plain = SearchUiService.SnippetRuns("без маркеров");
        Assert.Single(plain);
        Assert.False(plain[0].Matched);
    }

    [Fact]
    public void Notes_scan_matches_footnote_and_xref_spans_in_canonical_order()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + path))
        {
            db.Open();
            OracleModules.Exec(db, @"
INSERT INTO spans VALUES(1,1,0,1,'f',1,3,0,0,'','','','светильник в сноске');
INSERT INTO spans VALUES(1,1,0,2,'x',2,3,0,0,'','','','светильник параллели');
INSERT INTO spans VALUES(1,2,0,1,'n',NULL,NULL,0,0,'','','','светильник заголовка');
INSERT INTO spans VALUES(1,1,0,3,'w',NULL,NULL,0,0,'','','','светильник слова');
");
        }
        using var module = ModuleReader.Open(path);
        var hits = FtsSearch.SearchNotes(module, "светильник", 10);
        // kinds f/n/x only: the w span never matches; the header note (verse NULL) answers verse 1.
        Assert.Equal(3, hits.Count);
        Assert.Equal("GEN", hits[0].Book);
        Assert.Equal(1, hits[0].Chapter);
        Assert.Equal(3, hits[0].Verse);
        Assert.Contains("[светильник]", hits[0].Snippet);
        // Canonical order: both chapter-1 spans (f then x) before the chapter-2 header note.
        Assert.Equal(1, hits[1].Chapter);
        Assert.Equal(2, hits[2].Chapter);
        Assert.Equal(1, hits[2].Verse);
    }

    [Fact]
    public void Notes_scan_obeys_the_limit_and_empty_query()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + path))
        {
            db.Open();
            OracleModules.Exec(db, @"
INSERT INTO spans VALUES(1,1,0,1,'f',1,3,0,0,'','','','светильник раз');
INSERT INTO spans VALUES(1,1,0,2,'f',2,4,0,0,'','','','светильник два');
");
        }
        using var module = ModuleReader.Open(path);
        Assert.Single(FtsSearch.SearchNotes(module, "светильник", 1));
        Assert.Empty(FtsSearch.SearchNotes(module, "", 10));
        Assert.Empty(FtsSearch.SearchNotes(module, "светильник", 0));
    }

    [Fact]
    public void Service_search_uses_the_same_engine_contract()
    {
        var path = OracleModules.CreateSearchCorpusModule();
        using var module = ModuleReader.Open(path);
        var hits = SearchUiService.Search(module, "свет", false, 100);
        var hit = Assert.Single(hits);
        Assert.Equal("GEN", hit.Book);
        Assert.Contains("[свет]", hits[0].Snippet);
        // Phrase, prefix and glob — the operator set the UI documents.
        Assert.NotEmpty(SearchUiService.Search(module, "\"будет свет\"", false, 100));
        Assert.NotEmpty(SearchUiService.Search(module, "свет*", false, 100));
        Assert.NotEmpty(SearchUiService.Search(module, "св?т", false, 100));
        // FTS5 boolean syntax is literal text, not operators: nothing matches this as a query.
        Assert.Empty(SearchUiService.Search(module, "свет OR тьма", false, 100)
            .Where(h => h.Snippet.Contains("[or]")).ToList());
    }

    [Fact]
    public void Real_module_lexical_search_and_scope_counts()
    {
        var path = AwAuiTestData.Require(AwAuiTestData.ModuleFile("russyn.sb"), "russyn.sb");
        using var module = ModuleReader.Open(path);
        var hits = SearchUiService.Search(module, "свет", false, SearchUiService.FetchLimit);
        Assert.NotEmpty(hits);
        var ot = hits.Count(h => SearchUiService.MatchesScope(h.Book, SearchScope.OldTestament, null));
        var nt = hits.Count(h => SearchUiService.MatchesScope(h.Book, SearchScope.NewTestament, null));
        Assert.Equal(hits.Count(h => SearchUiService.MatchesScope(h.Book, SearchScope.All, null)), hits.Count);
        Assert.True(ot + nt <= hits.Count);
        Assert.True(ot > 0);
    }
}
