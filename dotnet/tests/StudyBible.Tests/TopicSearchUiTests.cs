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
/// Topic-search UI contract (M11 part 2): the screen states (hits / empty / index not
/// installed), the engine integration over a synthetic semantic-vec module, and the
/// live-data parity probes. Live tests no-op without STUDYBIBLE_DATA.
/// </summary>
public sealed class TopicSearchUiTests
{
    // ---------- synthetic semantic-vec module (dim=2) ----------

    private static byte[] EncodeVec(float scale, params sbyte[] lanes)
    {
        var blob = new byte[4 + lanes.Length];
        BitConverter.GetBytes(scale).CopyTo(blob, 0);
        for (var i = 0; i < lanes.Length; i++)
        {
            blob[4 + i] = unchecked((byte)lanes[i]);
        }
        return blob;
    }

    private static byte[] UnitVec(int dim, int lane)
    {
        var lanes = new sbyte[dim];
        lanes[lane] = 100;
        return EncodeVec(1.27f, lanes);
    }

    private static byte[] EncodePostings(params (long Id, int Weight)[] entries)
    {
        var bytes = new List<byte>();
        long prev = 0;
        foreach (var (id, w) in entries)
        {
            var delta = (ulong)(id - prev);
            prev = id;
            while (delta >= 0x80)
            {
                bytes.Add((byte)(delta & 0x7F | 0x80));
                delta >>= 7;
            }
            bytes.Add((byte)delta);
            bytes.Add((byte)w);
        }
        return bytes.ToArray();
    }

    private static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] ps)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in ps)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Minimal semantic-vec module, dim=2:
    /// term peace vid1 (sif 100) vec [1,0]; term love vid2 (sif 200) vec [0,1];
    /// verses vno1 GEN.1.1 vec [1,0], vno2 GEN.1.2 vec [0,1], vno3 GEN.1.3 vec [1,0];
    /// post_sem vid1 → [(1,255),(3,128)]; post_topic vid1 → [(1,255),(2,64)];
    /// post_xref vid1 → [(2,255)]; expand_sem vid1 → [(2,200)].
    /// </summary>
    private static string CreateSemanticModule(out string dir)
    {
        ModuleReader.EnsureProvider();
        dir = AwAuiTestData.NewTempDir();
        var modules = Path.Combine(dir, "modules");
        Directory.CreateDirectory(modules);
        var path = Path.Combine(modules, "semantic-vec.sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
CREATE TABLE off_verse(verse_no INTEGER PRIMARY KEY, book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL);
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE vec_verse(vid INTEGER PRIMARY KEY, book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE vec_term(vid INTEGER PRIMARY KEY, term TEXT NOT NULL, lang TEXT NOT NULL DEFAULT 'en', source TEXT NOT NULL DEFAULT '', blob BLOB NOT NULL);
CREATE TABLE sif_w(term_vid INTEGER PRIMARY KEY, w INTEGER NOT NULL);
CREATE TABLE term_norm(norm TEXT PRIMARY KEY, vid INTEGER NOT NULL);
CREATE TABLE term_stem(stem TEXT NOT NULL, prio INTEGER NOT NULL, vid INTEGER NOT NULL);
CREATE TABLE tmpl_match(vid INTEGER PRIMARY KEY, prefix TEXT NOT NULL, suffix TEXT NOT NULL, lang TEXT NOT NULL DEFAULT 'en');
CREATE TABLE term_alias(norm TEXT PRIMARY KEY, terms TEXT NOT NULL);
CREATE TABLE post_sem(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE post_topic(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE post_xref(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE expand_sem(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
INSERT INTO meta VALUES('format_version','1'),('id','semantic-vec'),('title','sem'),('language','en'),('direction','ltr'),('versification','eng'),('name_profile','en'),('book_order','syn'),('version','1'),('required',''),('semantic_dim','2');
INSERT INTO books VALUES(1,'GEN',1,'Genesis');
INSERT INTO off_verse VALUES(1,1,1,1),(2,1,1,2),(3,1,1,3);
INSERT INTO verses VALUES(1,1,1,'Peace be still.'),(1,1,2,'And love one another.'),(1,1,3,'The peace of God passes understanding.');
");
        Exec(db, "INSERT INTO vec_verse VALUES(1,1,1,1,$b)", ("$b", UnitVec(2, 0)));
        Exec(db, "INSERT INTO vec_verse VALUES(2,1,1,2,$b)", ("$b", UnitVec(2, 1)));
        Exec(db, "INSERT INTO vec_verse VALUES(3,1,1,3,$b)", ("$b", UnitVec(2, 0)));
        Exec(db, "INSERT INTO vec_term VALUES(1,'peace','en','',$b)", ("$b", UnitVec(2, 0)));
        Exec(db, "INSERT INTO vec_term VALUES(2,'love','en','',$b)", ("$b", UnitVec(2, 1)));
        Exec(db, "INSERT INTO sif_w VALUES(1,100),(2,200)");
        Exec(db, "INSERT INTO term_norm VALUES('peace',1),('love',2)");
        Exec(db, "INSERT INTO term_stem VALUES('peac',0,1),('love',0,2)");
        Exec(db, "INSERT INTO post_sem VALUES(1,2,$b)", ("$b", EncodePostings((1, 255), (3, 128))));
        Exec(db, "INSERT INTO post_topic VALUES(1,2,$b)", ("$b", EncodePostings((1, 255), (2, 64))));
        Exec(db, "INSERT INTO post_xref VALUES(1,1,$b)", ("$b", EncodePostings((2, 255))));
        Exec(db, "INSERT INTO expand_sem VALUES(1,1,$b)", ("$b", EncodePostings((2, 200))));
        Exec(db, "PRAGMA application_id=1396854065"); // 0x53424D31
        return path;
    }

    /// <summary>Translation module (eng) with verse texts, beside the semantic module.</summary>
    private static string CreateTranslationModule(string dir)
    {
        var modules = Path.Combine(dir, "modules");
        Directory.CreateDirectory(modules);
        var path = Path.Combine(modules, "engtest.sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
INSERT INTO meta VALUES('format_version','1'),('id','engtest'),('title','T'),('language','en'),('direction','ltr'),('versification','eng'),('name_profile','en'),('book_order','syn'),('version','1'),('required',''),('content_hash','synthhash');
INSERT INTO books VALUES(1,'GEN',1,'Genesis');
INSERT INTO verses VALUES(1,1,1,'Peace be still.'),(1,1,2,'And love one another.'),(1,1,3,'The peace of God passes understanding.');
");
        Exec(db, "PRAGMA application_id=1396854065");
        return path;
    }

    // ---------- engine states over the synthetic module ----------

    [Fact]
    public void Engine_returns_hits_for_topic_query()
    {
        CreateSemanticModule(out var dir);
        var tmPath = CreateTranslationModule(dir);
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        Assert.NotNull(engine);
        Assert.True(engine!.HasIndex);
        var hits = engine.Search("peace", 5);
        Assert.NotEmpty(hits);
        Assert.Contains(hits, h => h.Book == "GEN" && h.Chapter == 1 && h.Verse == 1);
        Assert.All(hits, h => Assert.NotEmpty(h.Snippet));
    }

    [Fact]
    public void Engine_returns_empty_for_unknown_topic()
    {
        CreateSemanticModule(out var dir);
        var tmPath = CreateTranslationModule(dir);
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        Assert.NotNull(engine);
        var hits = engine.Search("zzzqqq blargh", 5);
        Assert.Empty(hits);
    }

    [Fact]
    public void Engine_returns_empty_when_no_index_module()
    {
        // A translation module beside which no semantic-vec exists: the engine opens
        // but HasIndex is false and Search yields nothing.
        var dir = AwAuiTestData.NewTempDir();
        var tmPath = CreateTranslationModule(dir);
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        Assert.NotNull(engine);
        Assert.False(engine.HasIndex);
        Assert.Empty(engine.Search("peace", 5));
    }

    [Fact]
    public void Engine_does_not_throw_on_corrupt_blob()
    {
        CreateSemanticModule(out var dir);
        var semPath = Path.Combine(dir, "modules", "semantic-vec.sb");
        using (var db = new SqliteConnection("Data Source=" + semPath))
        {
            db.Open();
            Exec(db, "UPDATE vec_verse SET blob='junk' WHERE vid=1");
        }
        var tmPath = CreateTranslationModule(dir);
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        Assert.NotNull(engine);
        // The corrupt row is skipped like the oracle; the other candidates still hit.
        var hits = engine.Search("peace", 5);
        Assert.DoesNotContain(hits, h => h.Chapter == 1 && h.Verse == 1);
    }

    // ---------- live-data parity (no-op without STUDYBIBLE_DATA) ----------

    private static string? LiveTranslation()
    {
        var data = AwAuiTestData.DataDirectory();
        if (data == null) return null;
        var p = Path.Combine(data, "modules", "engbsb.sbz");
        return File.Exists(p) ? p : null;
    }

    [Fact]
    public void Live_anxiety_hits_matthew_6_34()
    {
        var tmPath = LiveTranslation();
        if (tmPath == null) return;
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        Assert.NotNull(engine);
        var hits = engine!.Search("anxiety over tomorrow", 5);
        Assert.NotEmpty(hits);
        Assert.Equal("MAT", hits[0].Book);
        Assert.Equal(6, hits[0].Chapter);
        Assert.Equal(34, hits[0].Verse);
    }

    [Fact]
    public void Live_garbage_query_is_empty()
    {
        var tmPath = LiveTranslation();
        if (tmPath == null) return;
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        Assert.NotNull(engine);
        Assert.Empty(engine!.Search("qwfp zxcvbnm", 50));
    }

    [Fact]
    public void Screen_run_touches_the_search_history_like_the_oracle()
    {
        // Oracle topic_search_screen.dart:119 — every run writes the query into the search
        // history (hist:search), the same record the text mode writes. The screen is a thin
        // component over AppServices, so the pin is the source contract: RunSearch must call
        // TouchSearchHistory before the background run starts. Only live (non-comment) code
        // counts: a commented-out call must fail this pin (review r2, muse N1).
        var lines = File.ReadAllLines(
            Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", "..", "src", "StudyBible.AppHost", "TopicSearchScreen.cs"));
        Assert.Contains("topic_search_screen.dart:119",
            string.Join(Environment.NewLine, lines), StringComparison.Ordinal);
        // Only live code counts: strip // line comments and /* … */ blocks, so a
        // commented-out call cannot satisfy the pin (review r2, muse N1).
        var live = new System.Text.StringBuilder();
        var inBlock = false;
        foreach (var line in lines)
        {
            var i = 0;
            while (i < line.Length)
            {
                if (!inBlock && i + 1 < line.Length && line[i] == '/' && line[i + 1] == '*')
                {
                    inBlock = true;
                    i += 2;
                    continue;
                }
                if (inBlock && i + 1 < line.Length && line[i] == '*' && line[i + 1] == '/')
                {
                    inBlock = false;
                    i += 2;
                    continue;
                }
                if (!inBlock && i + 1 < line.Length && line[i] == '/' && line[i + 1] == '/')
                {
                    break;
                }
                live.Append(line[i]);
                i++;
            }
            live.Append('\n');
        }
        Assert.Contains("TouchSearchHistory(q)", live.ToString(), StringComparison.Ordinal);
    }
}
