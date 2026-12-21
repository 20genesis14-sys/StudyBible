using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>ADR 0046 port/adapter tests over a synthetic prepared FTS module.</summary>
public class SearchEngineTests
{
    [Fact]
    public void Adapter_is_core_port_and_matches_scan_oracle()
    {
        var path = CreateModule();
        try
        {
            using var module = ModuleReader.Open(path);
            ISearchEngine engine = new FtsSearchEngine(module);
            foreach (var query in new[] { "свет", "свет*", "\"был свет\"", "свет тьма" })
            {
                var hits = engine.Search(query, 100);
                var scan = FtsSearch.ScanOracle(module, query, 100);
                Assert.Equal(scan.Count, hits.Count);
                foreach (var hit in hits)
                {
                    Assert.IsType<SearchHit>(hit);
                    Assert.Contains($"{hit.Book} {hit.Chapter}:{hit.Verse}",
                        scan.ConvertAll(x => $"{x.Book} {x.Chapter}:{x.Verse}"));
                }
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Absent_embedded_index_uses_scan_answer()
    {
        var path = CreateModule(createFts: false);
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.False(module.HasEmbeddedFts);
            ISearchEngine engine = new FtsSearchEngine(module);
            var hit = Assert.Single(engine.Search("свет", 10));
            Assert.Equal("GEN", hit.Book);
            Assert.Equal(2, hit.Verse);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Adapter_preserves_stale_norm_version_fallback()
    {
        var path = CreateModule(normVersion: "1");
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasEmbeddedFts);
            ISearchEngine engine = new FtsSearchEngine(module);
            var hit = Assert.Single(engine.Search("свет", 10));
            Assert.Contains("[свет]", hit.Snippet);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Corrupt_embedded_index_fails_loudly_instead_of_scan_fallback()
    {
        var path = CreateModule(corruptFts: true);
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasEmbeddedFts);
            ISearchEngine engine = new FtsSearchEngine(module);
            Assert.ThrowsAny<Exception>(() => engine.Search("свет", 10));
        }
        finally { File.Delete(path); }
    }

    private static string CreateModule(bool createFts = true, bool corruptFts = false, string normVersion = "2")
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-search-port-test-" + Guid.NewGuid().ToString("N") + ".sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
INSERT INTO meta VALUES('format_version','1'),('id','search-port-test'),('title','Search'),('language','ru'),('direction','ltr'),('versification','rsc'),('name_profile','syn'),('book_order','syn'),('version','1'),('required','pack'),('features','fts'),('norm_version',$nv);
INSERT INTO books VALUES(1,'GEN',1,'Бытие');
INSERT INTO verses VALUES(1,1,1,'В начале сотворил Бог небо и землю.'),(1,1,2,'И был свет и тьма.'),(1,1,3,'Всё сотворено.');
", ("$nv", normVersion));
        if (createFts)
        {
            if (corruptFts)
            {
                Exec(db, "CREATE VIRTUAL TABLE fts USING fts5(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61')");
                Exec(db, "INSERT INTO fts VALUES(NULL,NULL,NULL,'свет')");
            }
            else
            {
                Exec(db, "CREATE VIRTUAL TABLE fts USING fts5(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61')");
                var rows = new List<(string Code, long Chapter, long Verse, string Text)>();
                using (var read = db.CreateCommand())
                {
                    read.CommandText = "SELECT b.code, v.chapter, v.verse, v.text FROM verses v JOIN books b ON b.book_id = v.book_id";
                    using var reader = read.ExecuteReader();
                    while (reader.Read())
                    {
                        rows.Add((reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3)));
                    }
                }
                foreach (var (code, chapter, verse, text) in rows)
                {
                    Exec(db, "INSERT INTO fts VALUES($b,$c,$v,$n)",
                        ("$b", code), ("$c", chapter), ("$v", verse),
                        ("$n", Normalize.ForSearch(TextTools.CollapseSpaces(text))));
                }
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
