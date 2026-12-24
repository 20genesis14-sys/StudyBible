using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>One book row of a module, in module order.</summary>
public sealed record ModuleBook(string Code, long BookId, long Order, string Title);

/// <summary>One token-level word of a verse (tokens table / token_pack, ADR 0016).</summary>
public sealed record ModuleToken(ushort Verse, ushort Seq, string Surface, string Lemma, string Strong, string Morph, string Gloss)
{
    /// <summary>
    /// Strong code of the word as a reader reports it: the stored strong column when the
    /// module fills it (ugnt carries G17220, int_en carries none), otherwise the number the
    /// lemma carries. Modules ship tokens as their source states them, so the Hebrew modules
    /// (oshb) keep the Strong number inside the lemma and leave strong empty; the number is
    /// bare (no H prefix) — docs/OPEN-QUESTIONS.md 101, docs/DECISIONS.md.
    /// </summary>
    public string EffectiveStrong => Strong.Length > 0 ? Strong : StrongNumberOf(Lemma);

    /// <summary>
    /// The Strong number at the end of a lemma: "1980" → "1980", "d/1980" → "1980", "1177+" →
    /// "1177", "c/6214+" → "6214". The Hebrew lemma carries a morphology prefix chain before
    /// the last slash and a trailing "+" on 800 oshb tokens; neither is part of the number. A
    /// lemma with no number at the end (the prefix-only "l", "b") gives an empty string.
    /// </summary>
    public static string StrongNumberOf(string lemma)
    {
        if (lemma.Length == 0)
        {
            return string.Empty;
        }
        int slash = lemma.LastIndexOf('/');
        string tail = slash >= 0 ? lemma.Substring(slash + 1) : lemma;
        if (tail.Length > 0 && tail[^1] == '+')
        {
            tail = tail.Substring(0, tail.Length - 1);
        }
        if (tail.Length == 0)
        {
            return string.Empty;
        }
        foreach (char c in tail)
        {
            if (!char.IsAsciiDigit(c))
            {
                return string.Empty;
            }
        }
        return tail;
    }
}

/// <summary>One token→reading-flow-span map entry (alignment table / align_pack, ADR 0016).</summary>
public sealed record ModuleAlignEntry(ushort Verse, ushort TokenSeq, ushort Block, ushort Span);


/// <summary>
/// Defensive read-only reader of module format v1 (safe opening, chapter assembly,
/// ADR 0022 packed spans). SQLite and byte-level UTF-8 details stop at this boundary.
/// </summary>
public sealed class ModuleReader : IModuleReader
{
    private const long ApplicationId = 0x53424D31; // SBM1
    private const int DbConfigDefensive = 1010;
    private const int DbConfigDqsDml = 1013;
    private const int DbConfigDqsDdl = 1014;
    private static readonly object ProviderLock = new();
    private static bool _providerReady;

    private readonly SqliteConnection _connection;

    private ModuleReader(
        SqliteConnection connection,
        ModuleMeta meta,
        IReadOnlyDictionary<string, long> bookIds,
        IReadOnlyList<ModuleBook> books,
        bool hasSpanPack,
        bool hasEmbeddedFts,
        bool hasTokenPack,
        bool hasAlignPack,
        bool hasTokens,
        bool hasAlignment,
        bool hasChapters)
    {
        _connection = connection;
        Meta = meta;
        BookIds = bookIds;
        Books = books;
        HasSpanPack = hasSpanPack;
        HasEmbeddedFts = hasEmbeddedFts;
        HasTokenPack = hasTokenPack;
        HasAlignPack = hasAlignPack;
        HasTokens = hasTokens;
        HasAlignment = hasAlignment;
        HasChapterListing = hasChapters;
    }

    public ModuleMeta Meta { get; }

    public IReadOnlyDictionary<string, long> BookIds { get; }

    /// <summary>Books in module order, including their stored titles.</summary>
    public IReadOnlyList<ModuleBook> Books { get; }

    public bool HasSpanPack { get; }

    public bool HasEmbeddedFts { get; }

    /// <summary>token_pack carries rows (ADR 0022): packed tokens win over the tokens table.</summary>
    public bool HasTokenPack { get; }

    /// <summary>align_pack carries rows (ADR 0022): packed alignment wins over the alignment table.</summary>
    public bool HasAlignPack { get; }

    /// <summary>Token-level words are readable at all (tokens table or token_pack).</summary>
    public bool HasTokens { get; }

    /// <summary>Token→span map is readable at all (alignment table or align_pack).</summary>
    public bool HasAlignment { get; }

    /// <summary>
    /// The module carries block rows, so <see cref="Chapters"/> reports the chapters it really
    /// contains. False for modules with no reading flow (dictionaries, bare layers): callers
    /// then fall back to the versification.
    /// </summary>
    public bool HasChapterListing { get; }

    /// <summary>
    /// Open a .sb or stream-unpack a .sbz through the bounded disk cache. An invalid
    /// cached entry is rebuilt once from the source, mirroring Rust open_via_disk_cache.
    /// <paramref name="cacheBudgetBytes"/> is the disk budget of the cache directory applied
    /// on this open (null keeps <see cref="ModuleCache.DefaultBudgetBytes"/>).
    /// </summary>
    public static ModuleReader Open(string path, string? cacheDirectory = null, long? cacheBudgetBytes = null)
    {
        EnsureProvider();
        var cache = cacheDirectory ?? ModuleCache.DefaultDirectoryFor(path);
        for (var attempt = 0; ; attempt++)
        {
            string? physical = null;
            string? pendingMarker = null;
            FileStream? fingerprintSource = null;
            var reusedExisting = false;
            try
            {
                physical = ModuleCache.EnsureUnpacked(path, cache, cacheBudgetBytes ?? ModuleCache.DefaultBudgetBytes, out reusedExisting, out pendingMarker);
                if (reusedExisting && physical != null && !string.Equals(physical, path, StringComparison.Ordinal))
                {
                    // Retain a handle to the reused bytes before SQLite opens them, so
                    // InvalidateCorrupt can fingerprint the exact bytes that failed even
                    // if another process replaces the path before our catch runs.
                    fingerprintSource = ModuleCache.OpenForFingerprint(physical);
                }
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = physical,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Private,
                    Pooling = false,
                };
                var connection = new SqliteConnection(builder.ConnectionString);
                try
                {
                    connection.Open();
                    return FinishOpen(connection);
                }
                catch
                {
                    connection.Dispose();
                    throw;
                }
            }
            catch (Exception) when (attempt == 0 && reusedExisting && physical != null && !string.Equals(physical, path, StringComparison.Ordinal))
            {
                // The cached copy is invalid: release our own marker, then force-drop the
                // proven-corrupt bytes even if another opener holds a live marker on them
                // (that opener cannot succeed on the same bytes either). The fingerprint
                // comes from the retained handle (the bytes SQLite actually tried to open),
                // so a freshly published replacement is preserved by InvalidateCorrupt.
                ModuleCache.ReleasePendingMarker(pendingMarker);
                pendingMarker = null;
                var fingerprint = fingerprintSource != null ? ModuleCache.TryFingerprint(fingerprintSource) : null;
                if (fingerprint != null)
                {
                    ModuleCache.InvalidateCorrupt(physical, fingerprint);
                }
            }
            catch (ModuleCache.CacheEntryVanishedException) when (attempt == 0)
            {
                // A sibling evictor won even EnsureUnpacked's internal retries; rebuild once.
            }
            catch (SqliteException) when (attempt == 0 && !reusedExisting && physical != null && !string.Equals(physical, path, StringComparison.Ordinal))
            {
                // A freshly published cached entry vanished before SQLite opened it
                // (possible when the cache directory could not create a pending marker).
                // Rebuild once from the .sbz instead of failing the open.
                // Exclude our own marker so it does not block invalidation of the entry
                // we just failed to open; finally releases it.
                ModuleCache.Invalidate(physical, pendingMarker);
            }
            catch (SqliteException e)
            {
                throw new ModuleException(ModuleErrorKind.Sqlite, "SQLite: " + e.Message, e);
            }
            catch (IOException e)
            {
                throw new ModuleException(ModuleErrorKind.Io, "I/O: " + e.Message, e);
            }
            catch (UnauthorizedAccessException e)
            {
                throw new ModuleException(ModuleErrorKind.Io, "I/O: " + e.Message, e);
            }

            catch (InvalidDataException e)
            {
                throw ModuleException.BadFormat(e.Message);
            }
            finally
            {
                // The pending marker lives until this open has finished (or failed).
                ModuleCache.ReleasePendingMarker(pendingMarker);
                fingerprintSource?.Dispose();
            }
        }
    }

    /// <summary>Initialize the e_sqlite3 provider exactly once; exposed for tests/tools that build a module before opening it.</summary>
    public static void EnsureProvider()
    {
        lock (ProviderLock)
        {
            if (_providerReady)
            {
                return;
            }
            SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlite3());
            _providerReady = true;
        }
    }

    private static ModuleReader FinishOpen(SqliteConnection connection)
    {
        // mmap_size is deliberately zero rather than Rust's 8 MiB: Android lmkd
        // accounts mapped pages into PSS (arch doc §5.2). query_only goes last.
        Execute(connection, "PRAGMA trusted_schema=OFF; PRAGMA mmap_size=0; PRAGMA cache_size=-2000; PRAGMA query_only=ON");
        Configure(connection, DbConfigDefensive, 1);
        Configure(connection, DbConfigDqsDml, 0);
        Configure(connection, DbConfigDqsDdl, 0);

        var appId = Convert.ToInt64(Scalar(connection, "PRAGMA application_id") ?? 0L);
        if (appId != ApplicationId)
        {
            throw ModuleException.BadFormat($"application_id=0x{appId:x}");
        }
        foreach (var table in new[] { "meta", "books", "book_headers", "blocks", "spans", "verses" })
        {
            if (!TableExists(connection, table))
            {
                throw ModuleException.BadFormat("missing table " + table);
            }
        }
        foreach (var sql in new[]
        {
            "SELECT key, value FROM meta LIMIT 0",
            "SELECT book_id, code, ord, title FROM books LIMIT 0",
            "SELECT book_id, marker, text FROM book_headers LIMIT 0",
            "SELECT book_id, chapter, seq, marker FROM blocks LIMIT 0",
            "SELECT book_id, chapter, block, seq, kind, num, verse, start, len, style, attrs, caller, text FROM spans LIMIT 0",
            "SELECT book_id, chapter, verse, text FROM verses LIMIT 0",
        })
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
            }
            catch (SqliteException)
            {
                throw ModuleException.BadFormat(sql);
            }
        }

        var raw = new SortedDictionary<string, string>(StringComparer.Ordinal);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT CAST(key AS BLOB), CAST(value AS BLOB) FROM meta";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                raw[Text(reader, 0)] = Text(reader, 1);
            }
        }
        var meta = MetaFrom(raw);
        foreach (var required in meta.Required)
        {
            if (required != "pack")
            {
                throw ModuleException.Unsupported(required);
            }
        }

        var bookIds = new Dictionary<string, long>(StringComparer.Ordinal);
        var books = new List<ModuleBook>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT book_id, CAST(code AS BLOB), ord, CAST(title AS BLOB) FROM books ORDER BY ord";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var code = Text(reader, 1);
                var ord = reader.GetInt64(2);
                var title = Text(reader, 3);
                books.Add(new ModuleBook(code, id, ord, title));
                if (BookCode.TryCreate(code, out _))
                {
                    bookIds[code] = id;
                }
            }
        }

        var hasSpanPack = HasRowsInOptionalTable(connection, "span_pack");
        var hasTokenPack = HasRowsInOptionalTable(connection, "token_pack");
        var hasAlignPack = HasRowsInOptionalTable(connection, "align_pack");
        // Rust finish(): has_tokens/has_alignment are true when either the row table
        // exists or the pack carries rows; the pack path then wins over rows.
        var hasTokens = TableExists(connection, "tokens") || hasTokenPack;
        var hasAlignment = TableExists(connection, "alignment") || hasAlignPack;
        var hasFts = Convert.ToInt64(Scalar(connection,
            "SELECT count(*) FROM sqlite_schema WHERE name='fts' AND sql LIKE '%VIRTUAL TABLE%'") ?? 0L) > 0;
        var hasChapters = Scalar(connection, "SELECT 1 FROM blocks LIMIT 1") is not (null or DBNull);
        return new ModuleReader(connection, meta, bookIds, books, hasSpanPack, hasFts, hasTokenPack, hasAlignPack, hasTokens, hasAlignment, hasChapters);
    }

    private static ModuleMeta MetaFrom(IReadOnlyDictionary<string, string> raw)
    {
        string Get(string key) => raw.TryGetValue(key, out var value) ? value : string.Empty;
        if (Get("format_version") != "1")
        {
            throw ModuleException.BadFormat(raw.TryGetValue("format_version", out var v) ? "format_version=" + v : "format_version missing");
        }
        var id = Get("id");
        if (id.Length == 0)
        {
            throw ModuleException.BadFormat("empty id");
        }
        static IReadOnlyList<string> List(string value) =>
            value.Length == 0 ? Array.Empty<string>() : value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        return new ModuleMeta(
            id,
            Get("title"),
            Get("language"),
            Get("direction"),
            Get("versification"),
            Get("name_profile"),
            Get("book_order"),
            Get("version"),
            List(Get("required")),
            new Dictionary<string, string>(raw, StringComparer.Ordinal));
    }

    /// <summary>
    /// Token-level words of one chapter in verse/seq order (Rust Module::tokens).
    /// Packed token_pack rows win over the tokens table when the pack carries rows;
    /// empty for modules without either. Corrupt blobs surface as BadFormat.
    /// <paramref name="verseFrom"/>/<paramref name="verseTo"/> narrow the read to an
    /// inclusive verse range (a missing bound is the other one, so one verse is
    /// <c>(v, null)</c>); both null reads the whole chapter.
    /// </summary>
    public IReadOnlyList<ModuleToken> ReadTokens(string bookCode, ushort chapter, ushort? verseFrom = null, ushort? verseTo = null)
    {
        var result = new List<ModuleToken>();
        if (!HasTokens || !BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        string range = VerseRange(verseFrom, verseTo);
        object?[] args = VerseRangeArgs(bid, chapter, verseFrom, verseTo);
        if (HasTokenPack)
        {
            using var command = Command(_connection,
                "SELECT verse, blob FROM token_pack WHERE book_id=?1 AND chapter=?2" + range + " ORDER BY verse", args);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var verse = U16(reader.GetValue(0), "token_pack.verse");
                var blob = Bytes(reader.GetValue(1), "token_pack.blob");
                List<PackedToken> entries;
                try
                {
                    entries = PackReader.DecodeTokens(blob);
                }
                catch (InvalidDataException e)
                {
                    throw ModuleException.BadFormat(e.Message);
                }
                foreach (var e in entries)
                {
                    result.Add(new ModuleToken(verse, e.Seq, e.Surface, e.Lemma, e.Strong, e.Morph, e.Gloss));
                }
            }
            return result;
        }
        using (var command = Command(_connection,
            "SELECT verse, seq, CAST(surface AS BLOB), CAST(lemma AS BLOB), CAST(strong AS BLOB), CAST(morph AS BLOB), CAST(gloss AS BLOB) FROM tokens WHERE book_id=?1 AND chapter=?2" + range + " ORDER BY verse, seq",
            args))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                result.Add(new ModuleToken(
                    U16(reader.GetValue(0), "tokens.verse"),
                    U16(reader.GetValue(1), "tokens.seq"),
                    Text(reader, 2), Text(reader, 3), Text(reader, 4), Text(reader, 5), Text(reader, 6)));
            }
        }
        return result;
    }

    /// <summary>
    /// Token→span map of one chapter in verse/token_seq order (Rust Module::alignment).
    /// Packed align_pack rows win over the alignment table when the pack carries rows;
    /// empty for modules without either. Corrupt blobs surface as BadFormat.
    /// <paramref name="verseFrom"/>/<paramref name="verseTo"/> narrow the read to an
    /// inclusive verse range, like <see cref="ReadTokens"/>.
    /// </summary>
    public IReadOnlyList<ModuleAlignEntry> ReadAlignment(string bookCode, ushort chapter, ushort? verseFrom = null, ushort? verseTo = null)
    {
        var result = new List<ModuleAlignEntry>();
        if (!HasAlignment || !BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        string range = VerseRange(verseFrom, verseTo);
        object?[] args = VerseRangeArgs(bid, chapter, verseFrom, verseTo);
        if (HasAlignPack)
        {
            using var command = Command(_connection,
                "SELECT verse, blob FROM align_pack WHERE book_id=?1 AND chapter=?2" + range + " ORDER BY verse", args);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var verse = U16(reader.GetValue(0), "align_pack.verse");
                var blob = Bytes(reader.GetValue(1), "align_pack.blob");
                List<PackedAlign> entries;
                try
                {
                    entries = PackReader.DecodeAlign(blob);
                }
                catch (InvalidDataException e)
                {
                    throw ModuleException.BadFormat(e.Message);
                }
                foreach (var e in entries)
                {
                    result.Add(new ModuleAlignEntry(verse, e.TokenSeq, e.Block, e.Span));
                }
            }
            return result;
        }
        using (var command = Command(_connection,
            "SELECT verse, token_seq, block, span FROM alignment WHERE book_id=?1 AND chapter=?2" + range + " ORDER BY verse, token_seq",
            args))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                result.Add(new ModuleAlignEntry(
                    U16(reader.GetValue(0), "alignment.verse"),
                    U16(reader.GetValue(1), "alignment.token_seq"),
                    U16(reader.GetValue(2), "alignment.block"),
                    U16(reader.GetValue(3), "alignment.span")));
            }
        }
        return result;
    }

    /// <summary>
    /// Verse numbers the chapter carries token rows for, ascending: the cheap listing the
    /// interlinear feed reads before any verse, so a screen never decodes a whole chapter to
    /// learn which verses it has. Empty for modules without tokens or for an absent book.
    /// </summary>
    public IReadOnlyList<ushort> ReadTokenVerses(string bookCode, ushort chapter)
    {
        var result = new List<ushort>();
        if (!HasTokens || !BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        string sql = HasTokenPack
            ? "SELECT DISTINCT verse FROM token_pack WHERE book_id=?1 AND chapter=?2 ORDER BY verse"
            : "SELECT DISTINCT verse FROM tokens WHERE book_id=?1 AND chapter=?2 ORDER BY verse";
        using var command = Command(_connection, sql, bid, chapter);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(U16(reader.GetValue(0), "verse"));
        }
        return result;
    }

    /// <summary>SQL fragment of an inclusive verse range: empty when the read is the whole chapter.</summary>
    private static string VerseRange(ushort? verseFrom, ushort? verseTo) =>
        verseFrom is null && verseTo is null ? string.Empty : " AND verse BETWEEN ?3 AND ?4";

    /// <summary>Query arguments of a token/alignment read: book, chapter and, when the read is filtered, the range.</summary>
    private static object?[] VerseRangeArgs(long bookId, ushort chapter, ushort? verseFrom, ushort? verseTo)
    {
        if (verseFrom is null && verseTo is null)
        {
            return new object?[] { bookId, chapter };
        }
        ushort from = verseFrom ?? verseTo!.Value;
        ushort to = verseTo ?? verseFrom!.Value;
        return new object?[] { bookId, chapter, from, to };
    }

    /// <summary>Stored text of one book header marker, or null.</summary>
    public string? BookHeader(string bookCode, string marker)
    {
        if (!BookIds.TryGetValue(bookCode, out var bid))
        {
            return null;
        }
        using var command = Command(_connection,
            "SELECT CAST(text AS BLOB) FROM book_headers WHERE book_id=?1 AND marker=?2", bid, marker);
        var value = command.ExecuteScalar();
        return value is byte[] bytes ? BoundaryText.FromUtf8(bytes) : null;
    }

    /// <summary>All stored headers of one book, keyed by marker in ascending order.</summary>
    public IReadOnlyDictionary<string, string> ReadBookHeaders(string bookCode)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        using var command = Command(_connection,
            "SELECT CAST(marker AS BLOB), CAST(text AS BLOB) FROM book_headers WHERE book_id=?1 ORDER BY marker", bid);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[Text(reader, 0)] = Text(reader, 1);
        }
        return result;
    }

    /// <summary>
    /// Chapters the module really contains for a book, ascending (the blocks rows Rust
    /// compute_content_hash walks). Empty for a book the module does not carry and for a book
    /// whose chapters have no blocks — the same criterion <see cref="ReadChapter"/> uses.
    /// </summary>
    public IReadOnlyList<ushort> Chapters(string bookCode)
    {
        var result = new List<ushort>();
        if (!BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        using var command = Command(_connection,
            "SELECT DISTINCT chapter FROM blocks WHERE book_id=?1 ORDER BY chapter", bid);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(U16(reader.GetValue(0), "blocks.chapter"));
        }
        return result;
    }

    /// <summary>Raw verses.text rows of one chapter, verse ascending. Diagnostic/read surface used by the byte-parity oracle.</summary>
    public IReadOnlyDictionary<ushort, string> ReadRawVerseTexts(string bookCode, ushort chapter)
    {
        var result = new SortedDictionary<ushort, string>();
        if (!BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        using var command = Command(_connection,
            "SELECT verse, CAST(text AS BLOB) FROM verses WHERE book_id=?1 AND chapter=?2 ORDER BY verse", bid, chapter);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[U16(reader.GetValue(0), "verses.verse")] = Text(reader, 1);
        }
        return result;
    }

    /// <summary>Reassemble the reading flow of one chapter (Rust Module::chapter semantics).</summary>
    public Chapter? ReadChapter(string bookCode, ushort chapter)
    {
        if (!BookCode.TryCreate(bookCode, out _) || !BookIds.TryGetValue(bookCode, out var bid))
        {
            return null;
        }

        var verseTexts = new Dictionary<ushort, byte[]>();
        using (var command = Command(_connection,
            "SELECT verse, CAST(text AS BLOB) FROM verses WHERE book_id=?1 AND chapter=?2", bid, chapter))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                verseTexts[U16(reader.GetValue(0), "verses.verse")] = Bytes(reader.GetValue(1), "verses.text");
            }
        }

        var blocks = new List<(long Seq, string Marker)>();
        using (var command = Command(_connection,
            "SELECT seq, CAST(marker AS BLOB) FROM blocks WHERE book_id=?1 AND chapter=?2 ORDER BY seq", bid, chapter))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                blocks.Add((reader.GetInt64(0), Text(reader, 1)));
            }
        }
        if (blocks.Count == 0)
        {
            return null;
        }

        var result = new Chapter { Number = chapter };
        ushort? current = null;
        foreach (var (blockSeq, marker) in blocks)
        {
            var block = new Block { Marker = marker };
            var merged = new List<SpanRow>();
            using (var command = Command(_connection,
                "SELECT seq, CAST(kind AS BLOB), num, verse, start, len, CAST(style AS BLOB), CAST(attrs AS BLOB), CAST(caller AS BLOB), CAST(text AS BLOB) FROM spans WHERE book_id=?1 AND chapter=?2 AND block=?3 ORDER BY seq",
                bid, chapter, blockSeq))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    merged.Add(new SpanRow(
                        U16(reader.GetValue(0), "spans.seq"),
                        Text(reader, 1),
                        NullableU16(reader, 2, "spans.num"),
                        NullableU16(reader, 3, "spans.verse"),
                        NullableI64(reader, 4),
                        NullableI64(reader, 5),
                        Text(reader, 6),
                        Text(reader, 7),
                        Text(reader, 8),
                        Text(reader, 9)));
                }
            }

            var hadPack = false;
            if (HasSpanPack)
            {
                using var command = Command(_connection,
                    "SELECT blob FROM span_pack WHERE book_id=?1 AND chapter=?2 AND block=?3", bid, chapter, blockSeq);
                if (command.ExecuteScalar() is byte[] blob)
                {
                    hadPack = true;
                    List<PackedSpan> packEntries;
                    try
                    {
                        packEntries = PackReader.DecodeSpans(blob);
                    }
                    catch (InvalidDataException e)
                    {
                        throw ModuleException.BadFormat(e.Message);
                    }
                    foreach (var entry in packEntries)
                    {
                        merged.Add(new SpanRow(
                            entry.Seq,
                            "t",
                            null,
                            entry.Verse,
                            entry.Start,
                            entry.Len,
                            entry.Style,
                            entry.Attrs,
                            string.Empty,
                            entry.Text));
                    }
                }
            }
            if (hadPack)
            {
                // Rust sort_by_key is stable; OrderBy preserves the row-before-pack
                  // insertion order if a malformed module repeats a seq.
                merged = merged.OrderBy(static row => row.Seq).ToList();
            }

            foreach (var row in merged)
            {
                if (row.Verse is ushort verse)
                {
                    if (verse != 0 && current != verse)
                    {
                        block.Spans.Add(new Span.Verse(verse));
                    }
                    current = verse;
                }
                switch (row.Kind)
                {
                    case "v":
                        block.Spans.Add(new Span.Verse(row.Num ?? 0));
                        break;
                    case "t":
                    {
                        string text;
                        if (row.Verse is ushort v && row.Start is long start && row.Len is long len)
                        {
                            text = SliceOf(verseTexts, bookCode, chapter, v, start, len);
                        }
                        else
                        {
                            text = row.Text;
                        }
                        block.Spans.Add(new Span.Text(text, row.Style, row.Attrs));
                        break;
                    }
                    case "f":
                    case "x":
                        block.Spans.Add(new Span.Note(row.Kind[0], row.Caller, row.Text, row.Attrs));
                        break;
                }
            }
            result.Blocks.Add(block);
        }
        return result;
    }


    private static string SliceOf(IReadOnlyDictionary<ushort, byte[]> verses, string book, ushort chapter, ushort verse, long start, long len)
    {
        static ModuleException Error(string book, ushort chapter, ushort verse, long start, long len) =>
            ModuleException.BadFormat($"{book} {chapter}:{verse}: slice ({start},{len}) outside verse text");
        if (!verses.TryGetValue(verse, out var bytes) || start < 0 || len < 0 || start > bytes.Length || len > bytes.Length - start)
        {
            throw Error(book, chapter, verse, start, len);
        }
        try
        {
            return BoundaryText.FromUtf8(bytes.AsSpan((int)start, (int)len));
        }
        catch (ModuleException e) when (e.Kind == ModuleErrorKind.BadFormat)
        {
            throw Error(book, chapter, verse, start, len);
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params object?[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < parameters.Length; i++)
        {
            command.Parameters.AddWithValue("?" + (i + 1), parameters[i] ?? DBNull.Value);
        }
        return command;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Configure(SqliteConnection connection, int option, int value)
    {
        var handle = connection.Handle ?? throw new ModuleException(ModuleErrorKind.Sqlite, "SQLite: no open connection handle");
        var rc = SQLitePCL.raw.sqlite3_db_config(handle, option, value, out _);
        if (rc != 0)
        {
            throw new ModuleException(ModuleErrorKind.Sqlite, $"SQLite: sqlite3_db_config({option}) failed with {rc}");
        }
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = Command(connection,
            "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name=?1", table);
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L) > 0;
    }

    private static bool HasRowsInOptionalTable(SqliteConnection connection, string table)
    {
        if (!TableExists(connection, table))
        {
            return false;
        }
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM (SELECT 1 FROM " + table + " LIMIT 1)";
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L) > 0;
    }

    private static byte[] Bytes(object? value, string field) =>
        value is byte[] bytes ? bytes : throw ModuleException.BadFormat(field + " is not bytes");

    private static string Text(IDataRecord reader, int ordinal) => BoundaryText.FromUtf8(Bytes(reader.GetValue(ordinal), "text column"));

    private static ushort U16(object value, string field)
    {
        var n = Convert.ToInt64(value);
        if (n < 0 || n > ushort.MaxValue)
        {
            throw ModuleException.BadFormat(field + " outside u16");
        }
        return (ushort)n;
    }

    private static ushort? NullableU16(IDataRecord reader, int ordinal, string field) =>
        reader.IsDBNull(ordinal) ? null : U16(reader.GetValue(ordinal), field);

    private static long? NullableI64(IDataRecord reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToInt64(reader.GetValue(ordinal));

    /// <summary>
    /// Cross-reference rows of one chapter as (verse, text), ordered by block/seq —
    /// mirror of Rust Module::xrefs: spans kind='x' with a non-null verse. Serves both
    /// layer modules (kind='layer', block=0 shared xref-set, ADR 0023) and stray x-rows
    /// outside the reading flow. Empty when the book is absent.
    /// </summary>
    public IReadOnlyList<(ushort Verse, string Text)> ReadXrefs(string bookCode, ushort chapter)
    {
        var result = new List<(ushort, string)>();
        if (!BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        using var command = Command(_connection,
            "SELECT verse, CAST(text AS BLOB) FROM spans WHERE book_id=?1 AND chapter=?2 AND kind='x' AND verse IS NOT NULL ORDER BY block, seq",
            bid, (long)chapter);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add((U16(reader.GetValue(0), "spans.verse"), Text(reader, 1)));
        }
        return result;
    }

    /// <summary>Parameterized read-only query on the module connection (FTS5 search surface, M5).</summary>
    public SqliteCommand CreateQuery(string sql, params object?[] parameters) => Command(_connection, sql, parameters);

    /// <summary>Strict UTF-8 decode of a text column read as a blob, NFC-composed at the boundary.</summary>
    public static string Utf8(object? value, string field) => BoundaryText.FromUtf8(Bytes(value, field));

    public void Dispose() => _connection.Dispose();

    private sealed record SpanRow(
        ushort Seq,
        string Kind,
        ushort? Num,
        ushort? Verse,
        long? Start,
        long? Len,
        string Style,
        string Attrs,
        string Caller,
        string Text);
}
