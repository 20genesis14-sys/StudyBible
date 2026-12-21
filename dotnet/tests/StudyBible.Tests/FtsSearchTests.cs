using System;
using System.IO;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

public class FtsSearchTests
{
    [Fact]
    public void Match_and_snippet_over_embedded_fts()
    {
        var path = CreateFtsModule();
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasEmbeddedFts);
            var hits = FtsSearch.Search(module, "\u0441\u0432\u0435\u0442", 10);
            var hit = Assert.Single(hits);
            Assert.Equal("GEN", hit.Book);
            Assert.Equal(1, hit.Chapter);
            Assert.Equal(2, hit.Verse);
            Assert.Contains("[\u0441\u0432\u0435\u0442]", hit.Snippet);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Yo_folds_to_e_in_index_and_query()
    {
        // unicode61 keeps ё and е apart; the parity holds because BOTH the indexed
        // norm and the query pass through Normalize.ForSearch (C-13). Pin it.
        var path = CreateFtsModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var yo = FtsSearch.Search(module, "\u0432\u0441\u0451", 10);
            var ye = FtsSearch.Search(module, "\u0432\u0441\u0435", 10);
            Assert.Equal(ye.Count, yo.Count);
            Assert.Single(yo);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Prefix_phrase_and_and_queries_match_scan_oracle()
    {
        var path = CreateFtsModule();
        try
        {
            using var module = ModuleReader.Open(path);
            foreach (var query in new[] { "\u0441\u0432\u0435\u0442*", "\"\u0431\u044b\u043b \u0441\u0432\u0435\u0442\"", "\u0441\u0432\u0435\u0442 \u0442\u044c\u043c\u0430" })
            {
                var fts = FtsSearch.Search(module, query, 100);
                var scan = FtsSearch.ScanOracle(module, query, 100);
                Assert.Equal(scan.Count, fts.Count);
                for (var i = 0; i < scan.Count; i++)
                {
                    Assert.Contains($"{scan[i].Book} {scan[i].Chapter}:{scan[i].Verse}",
                        fts.ConvertAll(h => $"{h.Book} {h.Chapter}:{h.Verse}"));
                }
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Glob_falls_back_to_scan_and_matches()
    {
        var path = CreateFtsModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var hits = FtsSearch.Search(module, "\u0441\u0432*\u0442", 10);
            Assert.Single(hits);
            Assert.Contains("[\u0441\u0432\u0435\u0442]", hits[0].Snippet);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Duplicate_book_order_keeps_relational_scan_order()
    {
        var path = OracleModules.CreateModule(db =>
        {
            OracleModules.Exec(db, @"
  DELETE FROM books;
  INSERT INTO books VALUES(1,'AAA',1,'A'),(2,'BBB',1,'B');
  INSERT INTO verses VALUES(1,1,1,'light in a one'),(1,2,1,'light in a two'),(2,1,1,'light in b one');
  ");
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.False(module.HasEmbeddedFts);
            var hits = FtsSearch.Search(module, "light", 3);
            Assert.Equal(
                new[] { "AAA 1:1", "BBB 1:1", "AAA 2:1" },
                hits.ConvertAll(h => $"{h.Book} {h.Chapter}:{h.Verse}"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Stale_norm_version_ignores_embedded_index()
    {
        var path = CreateFtsModule(normVersion: "1");
        try
        {
            using var module = ModuleReader.Open(path);
            // Still correct answers — but produced by the scan path, not the stale index.
            var hits = FtsSearch.Search(module, "\u0441\u0432\u0435\u0442", 10);
            Assert.Single(hits);
        }
        finally { File.Delete(path); }
    }

    private static string CreateFtsModule(string normVersion = "2")
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-fts-test-" + Guid.NewGuid().ToString("N") + ".sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
INSERT INTO meta VALUES('format_version','1'),('id','fts-test'),('title','Fts'),('language','ru'),('direction','ltr'),('versification','rsc'),('name_profile','syn'),('book_order','syn'),('version','1'),('required','pack'),('features','fts'),('norm_version',$nv);
INSERT INTO books VALUES(1,'GEN',1,'Бытие');
INSERT INTO verses VALUES(1,1,1,'В начале сотворил Бог небо и землю.'),(1,1,2,'И был свет и тьма.'),(1,1,3,'Всё сотворено.');
CREATE VIRTUAL TABLE fts USING fts5(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61');
", ("$nv", normVersion));
        using (var read = db.CreateCommand())
        {
            read.CommandText = "SELECT b.code, v.chapter, v.verse, v.text FROM verses v JOIN books b ON b.book_id = v.book_id";
            using var reader = read.ExecuteReader();
            var rows = new System.Collections.Generic.List<(string, long, long, string)>();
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
}
