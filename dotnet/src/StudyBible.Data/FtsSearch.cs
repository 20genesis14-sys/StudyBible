using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>One verse hit of an embedded-FTS5 or scan search (mirrors Rust search::Hit).</summary>
public sealed record FtsHit(string Book, ushort Chapter, ushort Verse, string Snippet);

/// <summary>
/// Read-only FTS5 search over the module's embedded fts virtual table plus the scan
/// oracle used for glob terms and verification. Port of crates/studybible-store/src/search.rs
/// (M5): words normalized with Normalize.ForSearch and ANDed, quoted text is a phrase,
/// trailing-star word is a prefix, inner star/question is a glob — globs fall back to
/// the scan because FTS5 cannot express them. The embedded index is trusted only when
/// meta.norm_version matches SearchQuery.NormVersion, exactly like the Rust reader;
/// otherwise the scan path answers instead of a stale index.
/// </summary>
public static class FtsSearch
{
    /// <summary>Search one opened module; empty query or missing terms yield no hits.</summary>
    public static List<FtsHit> Search(ModuleReader module, string query, int limit)
    {
        var terms = SearchQuery.Parse(query);
        if (terms.Count == 0 || limit <= 0)
        {
            return new List<FtsHit>();
        }
        var normVersion = module.Meta.Raw.TryGetValue("norm_version", out var v) ? v : "1";
        var useFts = module.HasEmbeddedFts && normVersion == SearchQuery.NormVersion;
        if (!useFts || HasGlob(terms))
        {
            return Scan(module, terms, limit);
        }
        var ftsQuery = SearchQuery.FtsQuery(terms);
        var hits = new List<FtsHit>();
        using var command = module.CreateQuery(
            "SELECT CAST(book AS BLOB), chapter, verse, snippet(fts, 3, '[', ']', '\u2026', 8) " +
            "FROM fts WHERE fts MATCH ?1 ORDER BY rank LIMIT ?2", ftsQuery, (long)limit);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            hits.Add(new FtsHit(
                ModuleReader.Utf8(reader.GetValue(0), "fts.book"),
                checked((ushort)reader.GetInt64(1)),
                checked((ushort)reader.GetInt64(2)),
                reader.GetString(3)));
        }
        return hits;
    }

    /// <summary>Scan oracle: every verse of the module in canonical order, matched in managed code.</summary>
    public static List<FtsHit> ScanOracle(ModuleReader module, string query, int limit)
    {
        var terms = SearchQuery.Parse(query);
        if (terms.Count == 0 || limit <= 0)
        {
            return new List<FtsHit>();
        }
        return Scan(module, terms, limit);
    }

    private static bool HasGlob(List<SearchTerm> terms)
    {
        foreach (var t in terms)
        {
            if (t.Kind == SearchTermKind.Glob)
            {
                return true;
            }
        }
        return false;
    }

    private static List<FtsHit> Scan(ModuleReader module, List<SearchTerm> terms, int limit)
    {
        var hits = new List<FtsHit>();
        using var command = module.CreateQuery(
            "SELECT CAST(b.code AS BLOB), v.chapter, v.verse, CAST(v.text AS BLOB) " +
            "FROM verses v JOIN books b ON b.book_id = v.book_id ORDER BY b.ord, v.chapter, v.verse");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var norm = Normalize.ForSearch(TextTools.CollapseSpaces(
                ModuleReader.Utf8(reader.GetValue(3), "verses.text")));
            var snippet = SearchQuery.ScanMatch(norm, terms);
            if (snippet != null)
            {
                hits.Add(new FtsHit(
                    ModuleReader.Utf8(reader.GetValue(0), "books.code"),
                    checked((ushort)reader.GetInt64(1)),
                    checked((ushort)reader.GetInt64(2)),
                    snippet));
                if (hits.Count >= limit)
                {
                    break;
                }
            }
        }
        return hits;
    }
}
