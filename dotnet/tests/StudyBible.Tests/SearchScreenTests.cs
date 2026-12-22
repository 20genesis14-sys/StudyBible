using System;
using System.Collections.Generic;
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
        // OQ 112: OR/NOT are boolean operators. The corpus has no «тьма»: OR still
        // answers the свет verses, NOT excludes nothing — both non-empty, and the UI
        // accepts the syntax without breaking.
        Assert.NotEmpty(SearchUiService.Search(module, "свет OR тьма", false, 100));
        Assert.NotEmpty(SearchUiService.Search(module, "свет NOT тьма", false, 100));
        Assert.Empty(SearchUiService.Search(module, "свет -свет", false, 100));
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

    [Fact]
    public void Boolean_syntax_operators_in_the_boolean_parser()
    {
        // OQ 112 (owner decision 22 Dec): OR/NOT are operators of the boolean query syntax,
        // never plain lexemes — except inside quotes, where they stay ordinary words.
        var orQuery = SearchQuery.ParseBoolean("свет OR тьма");
        Assert.True(orQuery.Ok);
        Assert.Equal(SearchQuery.BoolNodeKind.Or, orQuery.Root!.Kind);
        var notQuery = SearchQuery.ParseBoolean("свет NOT тьма");
        Assert.Equal(SearchQuery.BoolNodeKind.And, notQuery.Root!.Kind);
        Assert.Equal(SearchQuery.BoolNodeKind.Not, notQuery.Root.Children[1].Kind);
        var quoted = SearchQuery.ParseBoolean("\"OR NOT\"");
        Assert.True(quoted.Ok);
        Assert.Equal(new SearchTerm(SearchTermKind.Phrase, "or not"), quoted.Root!.Term);
        // The flat legacy parser of the topic index still reads them as plain words.
        var flat = SearchQuery.Parse("свет OR тьма");
        Assert.Equal(new[] { "свет", "or", "тьма" }, flat.Select(t => t.Value).ToArray());
    }

    [Fact]
    public void Parentheses_group_and_minus_negates_in_the_boolean_parser()
    {
        // OQ 112: «(свет)» is a parenthesized group, «-свет» a negation — boolean query
        // syntax, shared by the FTS5 and scan implementations.
        var paren = SearchQuery.ParseBoolean("(свет)");
        Assert.True(paren.Ok);
        Assert.Equal(SearchQuery.BoolNodeKind.Term, paren.Root!.Kind);
        Assert.Equal(new SearchTerm(SearchTermKind.Word, "свет"), paren.Root.Term);
        var minus = SearchQuery.ParseBoolean("-свет");
        Assert.Equal(SearchQuery.BoolNodeKind.Not, minus.Root!.Kind);
        Assert.Equal(new SearchTerm(SearchTermKind.Word, "свет"), minus.Root.Child!.Term);
    }

    [Fact]
    public void Empty_notice_follows_the_scoped_hits_and_the_reference_card()
    {
        // The oracle reads the scoped list: a chip that empties the visible page re-explains
        // itself, a non-empty scope silences the notice, a visible reference card needs none.
        Assert.Equal(SearchUiService.EmptyNotice.None, SearchUiService.EmptyNoticeOf(5, false, false));
        Assert.Equal(SearchUiService.EmptyNotice.None, SearchUiService.EmptyNoticeOf(0, false, true));
        Assert.Equal(SearchUiService.EmptyNotice.Plain, SearchUiService.EmptyNoticeOf(0, false, false));
        Assert.Equal(SearchUiService.EmptyNotice.Strong, SearchUiService.EmptyNoticeOf(0, true, false));
        Assert.Equal(SearchUiService.EmptyNotice.None, SearchUiService.EmptyNoticeOf(3, true, false));
    }

    [Fact]
    public void Books_view_groups_in_canon_order_and_sorts_within_a_book()
    {
        var hits = new List<SearchUiHit>
        {
            new("JHN", 3, 16, "s"),
            new("GEN", 1, 3, "s"),
            new("JHN", 1, 1, "s"),
            new("MAT", 5, 3, "s"),
            new("ZZZ", 1, 1, "s"),
        };
        var groups = SearchUiService.GroupByBooks(hits);
        Assert.Equal(new[] { "GEN", "MAT", "JHN", "ZZZ" }, groups.Select(g => g.Book).ToArray());
        var john = groups.Single(g => g.Book == "JHN").Hits;
        Assert.Equal(new ushort[] { 1, 3 }, john.Select(h => h.Chapter).ToArray());
        Assert.Equal(new ushort[] { 1, 16 }, john.Select(h => h.Verse).ToArray());
    }

    [Fact]
    public void Snippet_runs_keep_edge_case_brackets_literal()
    {
        // Empty «[]» stays visible as plain text (it cannot be an engine match marker);
        // an unclosed «[» renders the remainder verbatim, unhighlighted.
        var empty = SearchUiService.SnippetRuns("а [] б");
        Assert.Equal(("а ", false), empty[0]);
        Assert.Equal(("[]", false), empty[1]);
        var open = SearchUiService.SnippetRuns("а [незакрытый");
        Assert.All(open, run => Assert.False(run.Matched));
        Assert.Equal("а [незакрытый", string.Concat(open.Select(r => r.Text)));
    }

    [Fact]
    public void Strong_suffix_accepts_ascii_letters_only()
    {
        // Oracle lexicon.dart:130 — the suffix class is [A-Za-z]: «G3056ж» is not a number.
        Assert.Null(SearchUiService.NormalizeStrong("G3056ж"));
        Assert.Null(SearchUiService.NormalizeStrong("G3056ё"));
        Assert.NotNull(SearchUiService.NormalizeStrong("G3056a"));
    }

    [Fact]
    public void Real_module_svet_hit_count_is_pinned()
    {
        // The 106 of the M2 evidence run, pinned against the fixture module: 106 lexical hits
        // for «свет» in russyn at the screen fetch limit.
        var path = AwAuiTestData.Require(AwAuiTestData.ModuleFile("russyn.sb"), "russyn.sb");
        using var module = ModuleReader.Open(path);
        var hits = SearchUiService.Search(module, "свет", false, SearchUiService.FetchLimit);
        Assert.Equal(106, hits.Count);
    }

    [Fact]
    public void Rail_sections_are_unique_and_in_shell_order()
    {
        // The composition the shell builds the rail from (F1 regression: a duplicated «Search»
        // item shipped in the first M2 revision).
        Assert.Equal(
            new[] { "home", "books", "chapters", "reading", "search", "entries", "library", "settings" },
            ReaderShell.RailSections.ToArray());
        Assert.Equal(ReaderShell.RailSections.Count, ReaderShell.RailSections.Distinct().Count());
    }

    [Fact]
    public void Strongs_layer_resolves_for_engbsb_and_not_for_russyn()
    {
        // Oracle find_strongs_layer: the readable «{id}-strongs.sbz» beside the module applies
        // when target_id + target_hash + tokenizer fit (engbsb pair of the fixture); no file
        // beside the module means no layer, silently — the module's own markup is the fallback.
        var dir = AwAuiTestData.NewTempDir();
        var modulesDir = System.IO.Path.Combine(dir, "modules");
        AwAuiTestData.LinkModule(modulesDir, "engbsb.sb");
        AwAuiTestData.LinkModule(modulesDir, "engbsb-strongs.sbz");
        var modulePath = System.IO.Path.Combine(modulesDir, "engbsb.sb");
        using var module = ModuleReader.Open(modulePath);
        using var resolved = SearchUiService.ResolveStrongsLayer(module, modulePath);
        Assert.NotNull(resolved.Layer);
        Assert.False(resolved.Mismatch);
        var hits = SearchUiService.SearchStrong(module, "G3056", 0, SearchUiService.StrongPage, resolved.Layer);
        Assert.NotEmpty(hits);

        var plainDir = AwAuiTestData.NewTempDir();
        var plainModules = System.IO.Path.Combine(plainDir, "modules");
        AwAuiTestData.LinkModule(plainModules, "russyn.sb");
        var plainPath = System.IO.Path.Combine(plainModules, "russyn.sb");
        using var plain = ModuleReader.Open(plainPath);
        using var none = SearchUiService.ResolveStrongsLayer(plain, plainPath);
        Assert.Null(none.Layer);
        Assert.False(none.Mismatch);
    }

    [Fact]
    public void Search_screen_checks_failure_before_touching_services()
    {
        // Structural pin of the failure path (F2): ReaderSession.Services throws when Start
        // failed, so Build must branch on ReaderSession.Failure before the first Services read.
        // (AwAUI components cannot be instantiated outside the UI runtime — this is the
        // mechanical form the project uses for laws, like ArchitectureTests.)
        var file = FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs");
        var text = System.IO.File.ReadAllText(file);
        // «= ReaderSession.Services» — an actual read, not the explanatory comment above the check.
        var failureAt = text.IndexOf("ReaderSession.Failure is", StringComparison.Ordinal);
        var servicesAt = text.IndexOf("= ReaderSession.Services", StringComparison.Ordinal);
        Assert.True(failureAt >= 0, "SearchScreen never checks ReaderSession.Failure");
        Assert.True(servicesAt > failureAt, "Services is read before the Failure check");
    }

    [Fact]
    public void Hit_tap_does_not_touch_the_history()
    {
        // F-new-1 (M2 r2): the oracle's _openHit (search_screen.dart:676-687) is pure navigation
        // into openVerse — only _run and _openRef touch the history. The pin cuts the OpenHit
        // method out of the source and forbids the touch inside it.
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        var start = text.IndexOf("private void OpenHit(", StringComparison.Ordinal);
        var end = text.IndexOf("private void RunSearch(", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "OpenHit method not found");
        var body = text.Substring(start, end - start);
        Assert.DoesNotContain("TouchSearchHistory", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Debounce_timer_guards_the_unmounted_component()
    {
        // F-new-2b: the timer callback fires on a threadpool thread and can run already queued
        // after OnUnmount — the oracle's mounted guard (search_screen.dart:503).
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        var unmountAt = text.IndexOf("void OnUnmount()", StringComparison.Ordinal);
        Assert.True(unmountAt >= 0, "OnUnmount not found");
        var unmountBody = text.Substring(unmountAt, Math.Min(400, text.Length - unmountAt));
        Assert.Contains("_disposed = true", unmountBody, StringComparison.Ordinal);
        var timerAt = text.IndexOf("new Timer(", StringComparison.Ordinal);
        Assert.True(timerAt >= 0, "debounce timer not found");
        var timerBody = text.Substring(timerAt, Math.Min(900, text.Length - timerAt));
        Assert.Contains("if (_disposed)", timerBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_search_never_throws_off_the_timer_thread()
    {
        // F-new-2c: the debounce auto-search invokes RunSearch on a threadpool thread, so the
        // synchronous prefix (history touches included) is wrapped — an exception degrades
        // into the error notice instead of escaping unhandled.
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        var wrapperAt = text.IndexOf("private void RunSearch(", StringComparison.Ordinal);
        Assert.True(wrapperAt >= 0, "RunSearch not found");
        var wrapper = text.Substring(wrapperAt, Math.Min(900, text.Length - wrapperAt));
        Assert.Contains("try", wrapper, StringComparison.Ordinal);
        Assert.Contains("catch (Exception", wrapper, StringComparison.Ordinal);
        Assert.Contains("RunSearchCore(router, fromSubmit)", wrapper, StringComparison.Ordinal);
    }


    [Fact]
    public void Tile_cache_is_touched_only_on_the_ui_thread()
    {
        // M2 r3 finding 1 (the F15 regression): pruning the tile cache inside the background
        // completion raced the per-keystroke Build enumeration of the same Dictionary. The cache
        // is UI-thread-only now: written by TileOf inside Build, pruned inside Build, and the
        // background completion never names it.
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        var occurrences = text.Split(new[] { "PruneTileCache" }, StringSplitOptions.None).Length - 1;
        Assert.Equal(2, occurrences); // the declaration plus exactly one call
        var buildAt = text.IndexOf("protected override Node Build()", StringComparison.Ordinal);
        var hitListAt = text.IndexOf("// Hit list: flat like the oracle", StringComparison.Ordinal);
        var callAt = text.IndexOf("PruneTileCache(allHits)", StringComparison.Ordinal);
        Assert.True(callAt > buildAt && callAt < hitListAt, "the prune call must live inside Build");
        var taskAt = text.IndexOf("_ = Task.Run(", StringComparison.Ordinal);
        var runEnd = text.IndexOf("// Next page of the reverse Strong search", StringComparison.Ordinal);
        var background = text.Substring(taskAt, runEnd - taskAt);
        Assert.DoesNotContain("TileCache", background, StringComparison.Ordinal);
    }

    [Fact]
    public void Fresh_screen_shows_no_empty_notice_before_the_first_run()
    {
        // M2 r3 finding 2: the oracle's _notice is null until _run computes it (search_screen.dart:109,
        // :268) — a freshly opened screen renders no «Nothing found.». The pin: the empty notice in
        // Build is gated on the _searched flag, and the flag is set inside the run.
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        Assert.Contains("else if (!busy && _searched.Value)", text, StringComparison.Ordinal);
        var runAt = text.IndexOf("private void RunSearchCore(", StringComparison.Ordinal);
        Assert.True(runAt >= 0, "RunSearchCore not found");
        var runBody = text.Substring(runAt, Math.Min(1600, text.Length - runAt));
        Assert.Contains("_searched.Value = true", runBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_sb_path_resets_the_results()
    {
        // M2 r3 finding 3: oracle _run (search_screen.dart:214-225) clears _allHits on the no-.sb
        // path — a stale list of the previous translation must not sit under the notice.
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        var runAt = text.IndexOf("private void RunSearchCore(", StringComparison.Ordinal);
        var nullAt = text.IndexOf("if (module is null)", runAt, StringComparison.Ordinal);
        Assert.True(nullAt > runAt, "module-null branch not found in RunSearchCore");
        var branch = text.Substring(nullAt, Math.Min(900, text.Length - nullAt));
        Assert.Contains("_hits.Value = new List<SearchUiHit>()", branch, StringComparison.Ordinal);
        Assert.Contains("_strongResults.Value = false", branch, StringComparison.Ordinal);
        Assert.Contains("_strongMore.Value = false", branch, StringComparison.Ordinal);
        Assert.Contains("_strongOffset = 0", branch, StringComparison.Ordinal);
    }

    [Fact]
    public void Books_view_falls_back_on_an_empty_title()
    {
        // M2 r3 finding 5: ?? does not catch an empty-string Title; the oracle's bookFull and
        // ReaderShell.BooksOf both fall back on empty, so the accordion header must too.
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        var viewAt = text.IndexOf("private Node BooksView(", StringComparison.Ordinal);
        Assert.True(viewAt >= 0, "BooksView not found");
        var body = text.Substring(viewAt, Math.Min(1400, text.Length - viewAt));
        Assert.Contains("string.IsNullOrEmpty(title)", body, StringComparison.Ordinal);
    }

    [Fact]
    public void No_dead_expanded_version_field_remains()
    {
        var text = System.IO.File.ReadAllText(FindRepoFile("dotnet/src/StudyBible.AppHost/SearchScreen.cs"));
        Assert.DoesNotContain("_expandedVersion", text, StringComparison.Ordinal);
    }
    private static string FindRepoFile(string relative)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, relative);
            if (System.IO.File.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new System.IO.FileNotFoundException("repo file not found: " + relative);
    }

}
