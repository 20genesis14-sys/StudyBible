using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.Tests;

/// <summary>
/// Shared synthetic-module builders for the oracle-contract tests. Same raw-SQL
/// approach as ModuleReaderTests/FtsSearchTests, factored so each contract file
/// states only its assertions.
/// </summary>
internal static class OracleModules
{
    internal static string CreateModule(Action<SqliteConnection> fill, string required = "pack", long applicationId = 0x53424D31)
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-oracle-" + Guid.NewGuid().ToString("N") + ".sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE span_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id, chapter, block));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
INSERT INTO meta VALUES('format_version','1'),('id','oracle-test'),('title','Oracle'),('language','ru'),('direction','ltr'),('versification','rsc'),('name_profile','syn'),('book_order','syn'),('version','1'),('required',$required);
INSERT INTO books VALUES(1,'GEN',1,'Бытие');
", ("$required", required));
        fill(db);
        Exec(db, "PRAGMA application_id=" + applicationId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return path;
    }

    /// <summary>
    /// The exact verse corpus of crates/studybible-store/tests/it/search.rs (SRC),
    /// with an embedded fts virtual table whose norm column is Normalize.ForSearch
    /// of each verse — the same indexing pipeline the Rust writer uses.
    /// </summary>
    internal static string CreateSearchCorpusModule(bool withFts = true, string normVersion = "2")
    {
        return CreateModule(db =>
        {
            Exec(db, "INSERT INTO meta VALUES('norm_version',$nv)", ("$nv", normVersion));
            Exec(db, @"
INSERT INTO verses VALUES
 (1,1,1,'В начале сотворил Бог небо и землю.'),
 (1,1,2,'Земля же была безвидна и пуста.'),
 (1,1,3,'И сказал Бог: да будет свет. И стал свет.'),
 (1,2,1,'Так совершены небо и земля.');
INSERT INTO blocks VALUES(1,1,0,'p'),(1,2,0,'p');
");
            if (!withFts)
            {
                return;
            }
            Exec(db, "CREATE VIRTUAL TABLE fts USING fts5(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61')");
            using (var read = db.CreateCommand())
            {
                read.CommandText = "SELECT b.code, v.chapter, v.verse, v.text FROM verses v JOIN books b ON b.book_id = v.book_id";
                var rows = new List<(string, long, long, string)>();
                using var reader = read.ExecuteReader();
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
        });
    }

    internal static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }

    internal sealed record PackedTestSpan(ushort Seq, ushort? Verse, uint? Start, uint? Len, string Style, string Attrs, string Text);

    /// <summary>LEB128 span_pack encoder, mirror of the format map §6 layout PackReader decodes.</summary>
    internal static byte[] EncodeSpans(params PackedTestSpan[] entries)
    {
        var pool = new List<string>();
        var indexes = new Dictionary<string, uint>(StringComparer.Ordinal);
        uint Index(string s)
        {
            if (indexes.TryGetValue(s, out var existing))
            {
                return existing;
            }
            var index = (uint)pool.Count;
            pool.Add(s);
            indexes[s] = index;
            return index;
        }
        foreach (var entry in entries)
        {
            Index(entry.Style);
            Index(entry.Attrs);
            Index(entry.Text);
        }
        var output = new MemoryStream();
        void Varint(ulong value)
        {
            while (true)
            {
                var b = (byte)(value & 0x7f);
                value >>= 7;
                if (value == 0)
                {
                    output.WriteByte(b);
                    return;
                }
                output.WriteByte((byte)(b | 0x80));
            }
        }
        Varint((ulong)pool.Count);
        foreach (var s in pool)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            Varint((ulong)bytes.Length);
            output.Write(bytes, 0, bytes.Length);
        }
        Varint((ulong)entries.Length);
        foreach (var entry in entries)
        {
            byte flags = 0;
            if (entry.Verse is not null) flags |= 1;
            if (entry.Start is not null && entry.Len is not null) flags |= 2;
            if (entry.Text.Length != 0) flags |= 4;
            output.WriteByte(flags);
            Varint(entry.Seq);
            if (entry.Verse is ushort verse) Varint(verse);
            if (entry.Start is uint start && entry.Len is uint len)
            {
                Varint(start);
                Varint(len);
            }
            Varint(Index(entry.Style));
            Varint(Index(entry.Attrs));
            if ((flags & 4) != 0) Varint(Index(entry.Text));
        }
        return output.ToArray();
    }
}
