using System;
using System.Collections.Generic;
using System.IO;

namespace StudyBible.Data;

/// <summary>
/// Reader of the semantic-vec topic module (ADR 0032/0044 layout, builder
/// tools/strongs/semantic/step03_build_module.py): term dictionaries (term_norm,
/// term_stem, term_alias), SIF weights (sif_w), question templates (tmpl_match),
/// int8 vectors (vec_term/vec_tmpl/vec_verse), posting blobs (post_sem/post_topic/
/// post_xref/expand_sem) and the eng-coordinate verse map (off_verse). Oracle:
/// apps/studybible-flutter/rust/src/api/semantic.rs — every SQL statement mirrors
/// the oracle's; missing optional tables (term_alias, post_xref in old modules)
/// read as empty, exactly like the oracle's failed prepare.
/// </summary>
public sealed class TopicIndexReader : IDisposable
{
    /// <summary>Module id searched by <see cref="FindAuxModule"/> (semantic.rs:29).</summary>
    public const string IndexName = "semantic-vec";

    /// <summary>work/strongs subdirectory searched by <see cref="FindAuxModule"/> (semantic.rs:30).</summary>
    public const string IndexSubdir = "semantic";

    private readonly ModuleReader _idx;
    private readonly bool _owns;

    public TopicIndexReader(ModuleReader idx, bool owns = false)
    {
        _idx = idx;
        _owns = owns;
    }

    /// <summary>The underlying module reader (meta, books).</summary>
    public ModuleReader Module => _idx;

    /// <summary>
    /// Walk up from the open translation module path looking for semantic-vec.sbz/.sb
    /// in modules/, work/strongs/semantic/ or beside the walked directory — mirror of
    /// find_aux_module (apps/studybible-flutter/rust/src/api/module.rs:803-827);
    /// .sbz is preferred over .sb at every level.
    /// </summary>
    public static string? FindAuxModule(string basePath, string sub = IndexSubdir, string name = IndexName)
    {
        var cur = new FileInfo(basePath).Directory;
        // The Rust walk starts at the path itself (a file or a directory); joining a
        // file path with "modules" never exists, so starting at the parent directory
        // is equivalent for files and correct for directories.
        var start = Directory.Exists(basePath) ? new DirectoryInfo(basePath) : cur;
        for (var p = start; p != null; p = p.Parent)
        {
            foreach (var ext in new[] { "sbz", "sb" })
            {
                var cand1 = Path.Combine(p.FullName, "modules", name + "." + ext);
                if (File.Exists(cand1))
                {
                    return cand1;
                }
                var cand2 = Path.Combine(p.FullName, "work", "strongs", sub, name + "." + ext);
                if (File.Exists(cand2))
                {
                    return cand2;
                }
                var cand3 = Path.Combine(p.FullName, name + "." + ext);
                if (File.Exists(cand3))
                {
                    return cand3;
                }
            }
        }
        return null;
    }

    /// <summary>Open the semantic-vec module found by <see cref="FindAuxModule"/>; null when absent.</summary>
    public static TopicIndexReader? OpenFor(string modulePath, string? cacheDirectory = null)
    {
        var path = FindAuxModule(modulePath);
        if (path == null)
        {
            return null;
        }
        try
        {
            return new TopicIndexReader(ModuleReader.Open(path, cacheDirectory), owns: true);
        }
        catch (ModuleException)
        {
            return null;
        }
    }

    /// <summary>semantic_dim from meta, default 256 (semantic.rs:1357-1364).</summary>
    public int VectorDim()
    {
        // The oracle parses usize: a negative or non-numeric value fails the parse and
        // falls back to 256 (semantic.rs:1357-1364); a negative int here would throw
        // OverflowException at the first new float[dim] instead.
        if (_idx.Meta.Raw.TryGetValue("semantic_dim", out var s) && int.TryParse(s, out var dim) && dim >= 0)
        {
            return dim;
        }
        return 256;
    }

    private long? ScalarLong(string sql, params object?[] ps)
    {
        using var command = _idx.CreateQuery(sql, ps);
        return command.ExecuteScalar() is long v ? v : null;
    }

    private byte[]? Blob(string sql, params object?[] ps)
    {
        using var command = _idx.CreateQuery(sql, ps);
        return command.ExecuteScalar() as byte[];
    }

    /// <summary>
    /// SIF weight of one term vid; null when absent or when the table itself is missing —
    /// the caller defaults to 200 exactly like the oracle's query_row(...).ok() (semantic.rs:368-372).
    /// </summary>
    public long? SifWeight(long vid)
    {
        try
        {
            return ScalarLong("SELECT w FROM sif_w WHERE term_vid=?1", vid);
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
    }

    /// <summary>vids of one exact norm (semantic.rs:803-804).</summary>
    public List<long> TermNormVids(string norm) => Vids("SELECT vid FROM term_norm WHERE norm=?1", norm);

    /// <summary>vids of one stem, best priority first, capped (semantic.rs:805-806).</summary>
    public List<long> TermStemVids(string stem, int limit = 4)
    {
        var vids = new List<long>();
        using var command = _idx.CreateQuery(
            "SELECT vid FROM term_stem WHERE stem=?1 ORDER BY prio ASC, vid ASC LIMIT " + limit.ToString(System.Globalization.CultureInfo.InvariantCulture), stem);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            vids.Add(reader.GetInt64(0));
        }
        return vids;
    }

    /// <summary>vids of a LIKE prefix pattern, at most 2 (semantic.rs:807).</summary>
    public List<long> TermPrefixVids(string likePattern) => Vids("SELECT vid FROM term_norm WHERE norm LIKE ?1 LIMIT 2", likePattern);

    private List<long> Vids(string sql, params object?[] ps)
    {
        var vids = new List<long>();
        using var command = _idx.CreateQuery(sql, ps);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            vids.Add(reader.GetInt64(0));
        }
        return vids;
    }

    /// <summary>
    /// True when both dense-channel tables prepare — the oracle takes
    /// prepare("SELECT blob FROM vec_term …").ok()? and prepare("… vec_tmpl …").ok()?
    /// before the accumulation loops, so a missing table on EITHER side drops the whole
    /// query vector (semantic.rs:958-960, 971-973). Checked once per query by QueryVector.
    /// </summary>
    public bool VecTablesPresent()
    {
        try
        {
            using var cterm = _idx.CreateQuery("SELECT blob FROM vec_term WHERE vid=?1", -1L);
            cterm.ExecuteScalar();
            using var ctmpl = _idx.CreateQuery("SELECT blob FROM vec_tmpl WHERE vid=?1", -1L);
            ctmpl.ExecuteScalar();
            return true;
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return false;
        }
    }

    /// <summary>int8 vector blob of a term, null when the row is absent (semantic.rs:959). A missing table is gated once per query by <see cref="VecTablesPresent"/>.</summary>
    public byte[]? VecTermBlob(long vid) => Blob("SELECT blob FROM vec_term WHERE vid=?1", vid);

    /// <summary>int8 vector blob of a question template, null when the row is absent (semantic.rs:972). A missing table is gated once per query by <see cref="VecTablesPresent"/>.</summary>
    public byte[]? VecTmplBlob(long vid) => Blob("SELECT blob FROM vec_tmpl WHERE vid=?1", vid);

    /// <summary>
    /// Verse row of one vid: book_id, chapter, verse, vector blob. Null when the row is
    /// absent or any column carries a foreign-typed value (TEXT in the blob column, NULLs,
    /// non-integer ids) — the oracle reads the row through query_row(...).ok(), so a row
    /// error is a skipped candidate, never an error out of the search (semantic.rs:1447-1462).
    /// </summary>
    public (long BookId, long Chapter, long Verse, byte[] Blob)? VecVerse(long vid)
    {
        using var command = _idx.CreateQuery("SELECT book_id, chapter, verse, blob FROM vec_verse WHERE vid=?1", vid);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        if (reader.GetValue(0) is not long bid || reader.GetValue(1) is not long ch
            || reader.GetValue(2) is not long vs || reader.GetValue(3) is not byte[] blob)
        {
            return null;
        }
        return (bid, ch, vs, blob);
    }

    /// <summary>post_sem posting blob of a term (semantic.rs:1038).</summary>
    public byte[]? PostSemBlob(long vid) => Blob("SELECT blob FROM post_sem WHERE term_vid=?1", vid);

    /// <summary>post_topic posting blob of a term (semantic.rs:1058).</summary>
    public byte[]? PostTopicBlob(long vid) => Blob("SELECT blob FROM post_topic WHERE term_vid=?1", vid);

    /// <summary>post_xref posting blob of a term; null also when the table is missing (semantic.rs:1059-1061 .ok()).</summary>
    public byte[]? PostXrefBlob(long vid)
    {
        try
        {
            return Blob("SELECT blob FROM post_xref WHERE term_vid=?1", vid);
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return null;
        }
    }

    /// <summary>expand_sem neighbor blob of a term, top-12 per term (semantic.rs:1024).</summary>
    public byte[]? ExpandSemBlob(long vid) => Blob("SELECT blob FROM expand_sem WHERE term_vid=?1", vid);

    /// <summary>All question templates (vid, prefix, suffix) — 82 rows in the live module (semantic.rs:916-923).</summary>
    public List<(long Vid, string Prefix, string Suffix)> TmplMatchAll()
    {
        var rows = new List<(long, string, string)>();
        using var command = _idx.CreateQuery("SELECT vid, prefix, suffix FROM tmpl_match");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
        }
        return rows;
    }

    /// <summary>All topic thesaurus aliases (norm, space-separated terms); empty when the table is missing (semantic.rs:1298-1302).</summary>
    public List<(string Norm, string Terms)> TermAliasAll()
    {
        var rows = new List<(string, string)>();
        try
        {
            using var command = _idx.CreateQuery("SELECT norm, terms FROM term_alias");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add((reader.GetString(0), reader.GetString(1)));
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            // old modules have no term_alias — expansion is skipped like the oracle's failed prepare
        }
        return rows;
    }

    /// <summary>off_verse eng-coordinate map: (book_id, chapter, verse) → verse_no (semantic.rs:1380-1395).</summary>
    public Dictionary<(long BookId, long Chapter, long Verse), long> OffVerseMap()
    {
        var map = new Dictionary<(long, long, long), long>(32_000);
        using var command = _idx.CreateQuery("SELECT verse_no, book_id, chapter, verse FROM off_verse");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[(reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3))] = reader.GetInt64(0);
        }
        return map;
    }

    /// <summary>book_id → code map of the index module (semantic.rs:1234-1239).</summary>
    public Dictionary<long, string> BookCodes()
    {
        var map = new Dictionary<long, string>();
        using var command = _idx.CreateQuery("SELECT book_id, CAST(code AS BLOB) FROM books");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetInt64(0)] = ModuleReader.Utf8(reader.GetValue(1), "books.code");
        }
        return map;
    }

    public void Dispose()
    {
        if (_owns)
        {
            _idx.Dispose();
        }
    }
}
