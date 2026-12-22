using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// OQ 112 boolean query syntax: parser shape, error tolerance, and FTS5-vs-scan parity
/// of both execution paths over one corpus (owner decision 22 Dec).
/// </summary>
public class BoolSearchTests
{
    [Fact]
    public void Space_separated_words_form_an_implicit_and()
    {
        var parsed = SearchQuery.ParseBoolean("light darkness");
        Assert.True(parsed.Ok);
        Assert.Equal(SearchQuery.BoolNodeKind.And, parsed.Root!.Kind);
        Assert.Equal(2, parsed.Root.Children.Count);
        Assert.Equal(new SearchTerm(SearchTermKind.Word, "light"), parsed.Root.Children[0].Term);
    }

    [Fact]
    public void Or_not_minus_and_parentheses_build_the_tree()
    {
        var or = SearchQuery.ParseBoolean("a OR b");
        Assert.Equal(SearchQuery.BoolNodeKind.Or, or.Root!.Kind);

        var not = SearchQuery.ParseBoolean("a NOT b");
        Assert.Equal(SearchQuery.BoolNodeKind.And, not.Root!.Kind);
        Assert.Equal(SearchQuery.BoolNodeKind.Not, not.Root.Children[1].Kind);

        var minus = SearchQuery.ParseBoolean("light -darkness");
        Assert.Equal(SearchQuery.BoolNodeKind.And, minus.Root!.Kind);
        Assert.Equal(SearchQuery.BoolNodeKind.Not, minus.Root.Children[1].Kind);
        Assert.Equal(new SearchTerm(SearchTermKind.Word, "darkness"), minus.Root.Children[1].Child!.Term);

        var minusGroup = SearchQuery.ParseBoolean("a -(b OR c)");
        var negated = minusGroup.Root!.Children[1];
        Assert.Equal(SearchQuery.BoolNodeKind.Not, negated.Kind);
        Assert.Equal(SearchQuery.BoolNodeKind.Or, negated.Child!.Kind);

        var group = SearchQuery.ParseBoolean("(a OR b) c");
        Assert.Equal(SearchQuery.BoolNodeKind.And, group.Root!.Kind);
        Assert.Equal(SearchQuery.BoolNodeKind.Or, group.Root.Children[0].Kind);
    }

    [Fact]
    public void Quoted_operators_are_plain_phrase_words()
    {
        var parsed = SearchQuery.ParseBoolean("\"or and not\"");
        Assert.True(parsed.Ok);
        Assert.Equal(SearchQuery.BoolNodeKind.Term, parsed.Root!.Kind);
        Assert.Equal(new SearchTerm(SearchTermKind.Phrase, "or and not"), parsed.Root.Term);

        var mixed = SearchQuery.ParseBoolean("light \"god OR not\" -darkness");
        Assert.True(mixed.Ok);
        Assert.Equal(new SearchTerm(SearchTermKind.Phrase, "god or not"), mixed.Root!.Children[1].Term);
    }

    [Fact]
    public void Escaped_quote_inside_phrase_is_a_literal_quote()
    {
        var parsed = SearchQuery.ParseBoolean("\"a \\\" b\"");
        Assert.True(parsed.Ok);
        // The quote char itself is not a token char, so the phrase normalizes to a b.
        Assert.Equal(new SearchTerm(SearchTermKind.Phrase, "a b"), parsed.Root!.Term);
    }

    [Fact]
    public void Lowercase_and_or_not_are_plain_words()
    {
        var parsed = SearchQuery.ParseBoolean("and or not");
        Assert.True(parsed.Ok);
        Assert.Equal(SearchQuery.BoolNodeKind.And, parsed.Root!.Kind);
        Assert.Equal(3, parsed.Root.Children.Count);
        foreach (var child in parsed.Root.Children)
        {
            Assert.Equal(SearchQuery.BoolNodeKind.Term, child.Kind);
        }
    }

    [Theory]
    [InlineData("(")]
    [InlineData(")")]
    [InlineData("a AND")]
    [InlineData("OR b")]
    [InlineData("a OR")]
    [InlineData("\"unclosed")]
    [InlineData("()")]
    [InlineData("-")]
    [InlineData("NOT")]
    public void Syntax_errors_are_reported_never_thrown(string query)
    {
        var parsed = SearchQuery.ParseBoolean(query);
        Assert.False(parsed.Ok);
        Assert.NotNull(parsed.Error);
    }

    [Fact]
    public void Leading_operator_reports_the_operator_not_a_parenthesis()
    {
        Assert.Equal("search: unexpected OR", SearchQuery.ParseBoolean("OR b").Error);
        Assert.Equal("search: unexpected AND", SearchQuery.ParseBoolean("AND x").Error);
        Assert.Equal("search: unexpected closing parenthesis", SearchQuery.ParseBoolean("a )").Error);
    }

    [Fact]
    public void Fts_compile_covers_positive_logic_and_skips_globs_and_pure_negation()
    {
        Assert.NotNull(SearchQuery.FtsCompile(SearchQuery.ParseBoolean("a b").Root!));
        Assert.NotNull(SearchQuery.FtsCompile(SearchQuery.ParseBoolean("a OR b").Root!));
        Assert.NotNull(SearchQuery.FtsCompile(SearchQuery.ParseBoolean("a -b").Root!));
        Assert.Null(SearchQuery.FtsCompile(SearchQuery.ParseBoolean("-a").Root!));
        Assert.Null(SearchQuery.FtsCompile(SearchQuery.ParseBoolean("a OR -b").Root!));
        Assert.Null(SearchQuery.FtsCompile(SearchQuery.ParseBoolean("li*ht").Root!));
        Assert.NotNull(SearchQuery.FtsCompile(SearchQuery.ParseBoolean("lig*").Root!));
    }

    private static string CreateBoolModule()
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-bool-test-" + Guid.NewGuid().ToString("N") + ".sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
INSERT INTO meta VALUES('format_version','1'),('id','bool-test'),('title','Bool'),('language','en'),('direction','ltr'),('versification','eng'),('name_profile','syn'),('book_order','syn'),('version','1'),('required','pack'),('features','fts'),('norm_version','2');
INSERT INTO books VALUES(1,'GEN',1,'Genesis'),(2,'EXO',2,'Exodus');
INSERT INTO verses VALUES
 (1,1,1,'god created heaven and earth'),
 (1,1,2,'darkness was over the deep'),
 (1,1,3,'god said let there be light'),
 (1,1,4,'light was good and god divided light from darkness'),
 (1,2,1,'the or and not of it'),
 (2,20,3,'no other gods before me');
CREATE VIRTUAL TABLE fts USING fts5(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61');
");
        using (var read = db.CreateCommand())
        {
            read.CommandText = "SELECT b.code, v.chapter, v.verse, v.text FROM verses v JOIN books b ON b.book_id = v.book_id";
            using var reader = read.ExecuteReader();
            var rows = new List<(string, long, long, string)>();
            while (reader.Read())
            {
                rows.Add((reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3)));
            }
            reader.Close();
            foreach (var (code, ch, v, text) in rows)
            {
                Exec(db, "INSERT INTO fts VALUES($b,$c,$v,$n)",
                    ("$b", code), ("$c", ch), ("$v", v),
                    ("$n", Normalize.ForSearch(TextTools.CollapseSpaces(text))));
            }
        }
        Exec(db, "PRAGMA application_id=" + 0x53424D31);
        return path;
    }

    private static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }

    private static List<string> Keys(List<FtsHit> hits) =>
        hits.ConvertAll(h => $"{h.Book} {h.Chapter}:{h.Verse}");

    public static TheoryData<string, string[]> Cases => new()
    {
        // implicit AND: light and darkness share only GEN 1:4
        { "light darkness", new[] { "GEN 1:4" } },
        // explicit AND and implicit AND agree
        { "light AND darkness", new[] { "GEN 1:4" } },
        // OR gathers both sides
        { "light OR darkness", new[] { "GEN 1:2", "GEN 1:3", "GEN 1:4" } },
        // minus excludes
        { "light -darkness", new[] { "GEN 1:3" } },
        { "light NOT darkness", new[] { "GEN 1:3" } },
        // negated group
        { "light -(darkness OR deep)", new[] { "GEN 1:3" } },
        // parentheses group the OR before the implicit AND
        { "(light OR darkness) god", new[] { "GEN 1:3", "GEN 1:4" } },
        // OR under AND where the OR branches alone hit rows without the AND term:
        // FTS5 must read it as (light OR darkness) AND heaven — no verse has heaven
        // together with light or darkness; a flat join reads light OR (darkness AND heaven).
        { "(light OR darkness) heaven", Array.Empty<string>() },
        // exact phrase
        { "\"let there be light\"", new[] { "GEN 1:3" } },
        // phrase whose words are operator keywords
        { "\"or and not\"", new[] { "GEN 2:1" } },
        // prefix still works
        { "lig* -darkness", new[] { "GEN 1:3" } },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Fts5_path_and_scan_path_agree(string query, string[] expected)
    {
        var path = CreateBoolModule();
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasEmbeddedFts);
            var fts = Keys(FtsSearch.Search(module, query, 100));
            var scan = Keys(FtsSearch.ScanOracle(module, query, 100));
            // The scan walks canonical order; the FTS5 path ranks — compare as sets,
            // then pin the exact expected set.
            Assert.Equal(scan.ToHashSet(), fts.ToHashSet());
            Assert.Equal(expected.ToHashSet(), fts.ToHashSet());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Pure_negative_and_or_negative_queries_fall_back_to_scan()
    {
        var path = CreateBoolModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var neg = Keys(FtsSearch.Search(module, "-light", 100));
            Assert.Equal(4, neg.Count);
            Assert.Contains("GEN 1:1", neg);
            Assert.Contains("GEN 1:2", neg);
            Assert.Contains("EXO 20:3", neg);
            // OR with a negative branch: FTS5 cannot express it, scan answers.
            var orNeg = Keys(FtsSearch.Search(module, "heaven OR -light", 100));
            Assert.Equal(Keys(FtsSearch.ScanOracle(module, "heaven OR -light", 100)).ToHashSet(), orNeg.ToHashSet());
            Assert.Contains("GEN 1:1", orNeg);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Glob_inside_boolean_logic_still_scans()
    {
        var path = CreateBoolModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var hits = Keys(FtsSearch.Search(module, "li*ht -darkness", 100));
            Assert.Equal(new[] { "GEN 1:3" }.ToHashSet(), hits.ToHashSet());
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("(")]
    [InlineData("light AND")]
    [InlineData("\"unclosed")]
    [InlineData("()")]
    public void Syntax_errors_yield_empty_results_not_crashes(string query)
    {
        var path = CreateBoolModule();
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.Empty(FtsSearch.Search(module, query, 100));
            Assert.Empty(FtsSearch.ScanOracle(module, query, 100));
            Assert.Empty(FtsSearch.SearchNotes(module, query, 100));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Deeply_nested_parentheses_are_an_error_not_a_stack_overflow()
    {
        var deep = new string('(', 10000) + "light" + new string(')', 10000);
        var parsed = SearchQuery.ParseBoolean(deep);
        Assert.False(parsed.Ok);
        Assert.NotNull(parsed.Error);

        var path = CreateBoolModule();
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.Empty(FtsSearch.Search(module, deep, 100));
            Assert.Empty(FtsSearch.ScanOracle(module, deep, 100));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Deeply_chained_not_is_an_error_not_a_stack_overflow()
    {
        var deep = string.Concat(Enumerable.Repeat("NOT ", 10000)) + "light";
        var parsed = SearchQuery.ParseBoolean(deep);
        Assert.False(parsed.Ok);
        Assert.NotNull(parsed.Error);
    }

    [Fact]
    public void Nesting_inside_the_depth_cap_still_parses()
    {
        var ok = new string('(', 100) + "light" + new string(')', 100);
        var parsed = SearchQuery.ParseBoolean(ok);
        Assert.True(parsed.Ok, parsed.Error);
    }

    [Fact]
    public void Nesting_at_exactly_the_cap_parses_one_more_is_an_error()
    {
        // MaxBoolDepth is 128: the k-th parenthesis descends at depth k-1, so 128 levels fit.
        var atCap = new string('(', 128) + "light" + new string(')', 128);
        Assert.True(SearchQuery.ParseBoolean(atCap).Ok);

        var overCap = new string('(', 129) + "light" + new string(')', 129);
        var parsed = SearchQuery.ParseBoolean(overCap);
        Assert.False(parsed.Ok);
        Assert.Equal("search: query nested too deeply", parsed.Error);
    }

    [Fact]
    public void Long_minus_chain_at_the_cap_parses_one_more_is_an_error()
    {
        var atCap = string.Concat(Enumerable.Repeat("-", 128)) + "light";
        Assert.True(SearchQuery.ParseBoolean(atCap).Ok);

        var overCap = string.Concat(Enumerable.Repeat("-", 129)) + "light";
        var parsed = SearchQuery.ParseBoolean(overCap);
        Assert.False(parsed.Ok);
        Assert.Equal("search: query nested too deeply", parsed.Error);

        var huge = string.Concat(Enumerable.Repeat("-", 10000)) + "light";
        Assert.False(SearchQuery.ParseBoolean(huge).Ok);
    }

    [Fact]
    public void Snippet_marks_only_positive_terms()
    {
        var path = CreateBoolModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var hit = Assert.Single(FtsSearch.ScanOracle(module, "light -darkness", 10));
            Assert.Contains("[light]", hit.Snippet);
            Assert.DoesNotContain("[darkness]", hit.Snippet);
        }
        finally { File.Delete(path); }
    }
}
