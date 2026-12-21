using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>One FTS hit of the translation sidecar index, in bm25 rank order.</summary>
public sealed record TopicFtsHit(string Book, long Chapter, long Verse);

/// <summary>
/// FTS sidecar index of a translation module for the topical search channel
/// (oracle: crates/studybible-store/src/search.rs:282-395 as used from
/// apps/studybible-flutter/rust/src/api/semantic.rs:1090-1180). Translation
/// modules carry no embedded fts table, so the oracle opens or rebuilds
/// "<module>.idx" — a SQLite fts5 cache keyed by meta module =
/// content_hash + ":" + tokenizer version. This port opens the same file
/// (Path.ChangeExtension(path, "idx")), validates the same key, rebuilds
/// with the same schema when the key mismatches and the file is writable, and
/// otherwise degrades to an empty FTS channel — never an error, exactly like
/// the oracle's `if let Ok(sidx)`.
/// </summary>
public sealed class TopicFtsIndex : IDisposable
{
    private const string Schema =
        "CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);" +
        "CREATE VIRTUAL TABLE IF NOT EXISTS fts USING fts5(" +
        "book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61');";

    private readonly SqliteConnection _conn;

    private TopicFtsIndex(SqliteConnection conn) => _conn = conn;

    /// <summary>
    /// Open (or rebuild) the sidecar index of one translation module; null when the
    /// cache cannot be opened or rebuilt — the FTS channel then stays empty.
    /// </summary>
    public static TopicFtsIndex? Open(string modulePath, ModuleReader module)
    {
        var idxPath = Path.ChangeExtension(modulePath, "idx");
        SqliteConnection conn;
        try
        {
            conn = new SqliteConnection("Data Source=" + idxPath);
            conn.Open();
            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = Schema;
                pragma.ExecuteNonQuery();
            }
        }
        catch (SqliteException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        var key = (module.Meta.Raw.TryGetValue("content_hash", out var hash) ? hash : string.Empty)
            + ":" + SearchQuery.NormVersion;
        string? stored = null;
        using (var meta = conn.CreateCommand())
        {
            meta.CommandText = "SELECT value FROM meta WHERE key='module'";
            stored = meta.ExecuteScalar() as string;
        }
        if (stored != key)
        {
            try
            {
                Rebuild(conn, module);
                using var insert = conn.CreateCommand();
                insert.CommandText = "INSERT OR REPLACE INTO meta VALUES('module', $k)";
                var p = insert.CreateParameter();
                p.ParameterName = "$k";
                p.Value = key;
                insert.Parameters.Add(p);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                conn.Dispose();
                return null; // read-only modules directory — empty channel, not an error
            }
            catch (IOException)
            {
                conn.Dispose();
                return null;
            }
        }
        return new TopicFtsIndex(conn);
    }

    private static void Rebuild(SqliteConnection conn, ModuleReader module)
    {
        using var tx = conn.BeginTransaction();
        using (var drop = conn.CreateCommand())
        {
            drop.Transaction = tx;
            drop.CommandText = "DROP TABLE IF EXISTS fts;" +
                "CREATE VIRTUAL TABLE fts USING fts5(" +
                "book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61');";
            drop.ExecuteNonQuery();
        }
        using var read = module.CreateQuery(
            "SELECT CAST(b.code AS BLOB), v.chapter, v.verse, CAST(v.text AS BLOB) " +
            "FROM verses v JOIN books b ON b.book_id = v.book_id");
        using var reader = read.ExecuteReader();
        using var insert = conn.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = "INSERT INTO fts VALUES($b, $c, $v, $n)";
        var pb = insert.CreateParameter(); pb.ParameterName = "$b"; insert.Parameters.Add(pb);
        var pc = insert.CreateParameter(); pc.ParameterName = "$c"; insert.Parameters.Add(pc);
        var pv = insert.CreateParameter(); pv.ParameterName = "$v"; insert.Parameters.Add(pv);
        var pn = insert.CreateParameter(); pn.ParameterName = "$n"; insert.Parameters.Add(pn);
        while (reader.Read())
        {
            pb.Value = ModuleReader.Utf8(reader.GetValue(0), "books.code");
            pc.Value = reader.GetInt64(1);
            pv.Value = reader.GetInt64(2);
            pn.Value = Normalize.ForSearch(TextTools.CollapseSpaces(ModuleReader.Utf8(reader.GetValue(3), "verses.text")));
            insert.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>
    /// Ranked fts5 hits of one normalized query word/phrase/prefix, at most limit,
    /// bm25 order (search.rs:361-395). Empty when the query parses to nothing.
    /// </summary>
    public List<TopicFtsHit> Search(string query, int limit)
    {
        var terms = SearchQuery.Parse(query);
        var hits = new List<TopicFtsHit>();
        if (terms.Count == 0)
        {
            return hits;
        }
        string ftsQuery;
        try
        {
            ftsQuery = SearchQuery.FtsQuery(terms);
        }
        catch (ArgumentException)
        {
            return hits;
        }
        try
        {
            using var command = conn2().CreateCommand();
            command.CommandText = "SELECT CAST(book AS BLOB), chapter, verse FROM fts WHERE fts MATCH $q ORDER BY rank LIMIT $l";
            var pq = command.CreateParameter(); pq.ParameterName = "$q"; pq.Value = ftsQuery; command.Parameters.Add(pq);
            var pl = command.CreateParameter(); pl.ParameterName = "$l"; pl.Value = (long)limit; command.Parameters.Add(pl);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                hits.Add(new TopicFtsHit(
                    ModuleReader.Utf8(reader.GetValue(0), "fts.book"),
                    reader.GetInt64(1),
                    reader.GetInt64(2)));
            }
        }
        catch (SqliteException)
        {
            // a malformed fts query reads as zero hits, like the oracle's Err continue
        }
        return hits;
    }

    private SqliteConnection conn2() => _conn;

    public void Dispose() => _conn.Dispose();
}
