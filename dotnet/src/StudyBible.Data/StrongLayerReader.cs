using System;
using System.Collections.Generic;
using System.Linq;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>One links-table row of a Strong layer (ADR 0025): word w1-index → dStrong key(s).</summary>
public sealed record StrongLink(ushort Verse, ushort Word, string Ref, string Strong, byte Conf, string Flags, string Source);

/// <summary>One verse of Strong-search output with sorted deduplicated w1 word indexes (Rust StrongHit).</summary>
public sealed record StrongHit(string Book, ushort Chapter, ushort Verse, IReadOnlyList<ushort> Words, string Snippet);

/// <summary>
/// Strong number as a comparison key (H|G, number, suffix): zero padding and case do
/// not matter (`H29` ≡ `H0029`, `h29g` ≡ `H0029G`). Lowercase v..z of 4-digit codes are
/// dStrong twins №22+ and never merge with uppercase (search.rs strong_key).
/// </summary>
public readonly struct StrongKey : IEquatable<StrongKey>
{
    public readonly char Prefix;
    public readonly uint Number;
    /// <summary>' ' — no suffix in the source code.</summary>
    public readonly char Suffix;

    private StrongKey(char prefix, uint number, char suffix) => (Prefix, Number, Suffix) = (prefix, number, suffix);

    /// <summary>Direct key construction for the fallback chain (uW truncation, suffix removal) — no reparse of a string form.</summary>
    internal static StrongKey Of(char prefix, uint number, char suffix) => new(prefix, number, suffix);

    public static bool TryParse(string? code, out StrongKey key)
    {
        key = default;
        if (code == null)
        {
            return false;
        }
        var s = code.Trim();
        if (s.Length < 2)
        {
            return false;
        }
        var prefix = char.ToUpperInvariant(s[0]);
        if (prefix != 'H' && prefix != 'G')
        {
            return false;
        }
        var rest = s.Substring(1);
        var dlen = 0;
        while (dlen < rest.Length && rest[dlen] is >= '0' and <= '9')
        {
            dlen++;
        }
        if (dlen == 0 || dlen > 5 || !uint.TryParse(rest.Substring(0, dlen), out var num))
        {
            return false;
        }
        var tail = rest.Substring(dlen);
        char suffix;
        if (tail.Length == 0)
        {
            suffix = ' ';
        }
        else if (tail.Length == 1 && dlen == 4 && tail[0] is >= 'v' and <= 'z')
        {
            // Twins №22+ — lowercase only and only at 4 digits.
            suffix = tail[0];
        }
        else if (tail.Length == 1)
        {
            suffix = char.ToUpperInvariant(tail[0]);
        }
        else
        {
            return false;
        }
        key = new StrongKey(prefix, num, suffix);
        return true;
    }

    /// <summary>
    /// Query key vs a stored number: a query without suffix covers any dStrong variant
    /// of the classic number (`H1254` also finds `H1254A`); with a suffix it is strict.
    /// </summary>
    public bool Matches(StrongKey stored) =>
        Prefix == stored.Prefix && Number == stored.Number && (Suffix == ' ' || Suffix == stored.Suffix);

    public bool Equals(StrongKey other) => Prefix == other.Prefix && Number == other.Number && Suffix == other.Suffix;
    public override bool Equals(object? obj) => obj is StrongKey other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Prefix, Number, Suffix);
}

/// <summary>
/// Reading of *-strongs layer modules (ADR 0025): links rows, the derived fast path
/// (links_strong index + links_extra, derive.rs) and the reverse Strong-number search
/// with the exact Rust fallback chain (search.rs search_strong_window/strong_chain).
/// The layer is applied only when target_id+target_hash+tokenizer of its meta match
/// the target module (strongs_layer_fits).
/// </summary>
public sealed class StrongLayerReader
{
    /// <summary>Full scan of the layer (Rust STRONG_LAYER_SQL, a frozen constant shared with EXPLAIN receipts).</summary>
    public const string ScanSql = "SELECT book_id, chapter, verse, word, strong FROM links\n                 WHERE strong != ''\n                 ORDER BY book_id, chapter, verse, word";

    /// <summary>Fast path over links (GLOB, not LIKE — LIKE degenerates to a covering scan).</summary>
    public const string FastLinksSql = "SELECT book_id, chapter, verse, word, strong FROM links WHERE strong GLOB ?1";

    /// <summary>Fast path over second-and-later numbers of a cell, stored as own rows.</summary>
    public const string FastExtraSql = "SELECT book_id, chapter, verse, word, strong FROM links_extra WHERE strong GLOB ?1";

    /// <summary>Name of the derived index on links.strong (derive.rs LINKS_STRONG_INDEX).</summary>
    public const string LinksStrongIndexName = "links_strong";

    private readonly ModuleReader _layer;

    public StrongLayerReader(ModuleReader layer)
    {
        _layer = layer;
        HasLinks = XrefReader.TableExists(layer, "links");
        var hasLinksExtra = XrefReader.TableExists(layer, "links_extra");
        using var index = layer.CreateQuery(
            "SELECT EXISTS(SELECT 1 FROM sqlite_schema WHERE type='index' AND tbl_name='links' AND name=?1)", LinksStrongIndexName);
        var hasIndex = Convert.ToInt64(index.ExecuteScalar() ?? 0L) != 0;
        // The fast path is possible only with both the index and the second-numbers
        // table: an index without it would return an incomplete result (derive.rs).
        HasStrongFastPath = HasLinks && hasLinksExtra && hasIndex;
    }

    public bool HasLinks { get; }

    public bool HasStrongFastPath { get; }

    /// <summary>
    /// The layer fits the target module (strongs_layer_fits): target_id and target_hash
    /// of the layer meta extra match the module id/content_hash and the tokenizer matches w1.
    /// </summary>
    public bool Fits(ModuleReader module)
    {
        var raw = _layer.Meta.Raw;
        string Extra(string key) => raw.TryGetValue(key, out var v) ? v : string.Empty;
        return Extra("target_id") == module.Meta.Id
            && Extra("tokenizer") == TextTools.WordsVersion
            && Extra("target_hash") == (module.Meta.Raw.TryGetValue("content_hash", out var h) ? h : string.Empty);
    }

    /// <summary>
    /// links rows of one chapter ordered by verse, word (Rust Module::links). Layers
    /// addressing books missing from their own books table resolve book_id through the
    /// builtin catalog order_list — the same fallback the Rust reader uses.
    /// </summary>
    public IReadOnlyList<StrongLink> ReadLinks(string bookCode, ushort chapter)
    {
        var result = new List<StrongLink>();
        if (!HasLinks)
        {
            return result;
        }
        if (!_layer.BookIds.TryGetValue(bookCode, out var bid))
        {
            if (!BookCode.TryCreate(bookCode, out var code) || BookCatalog.Builtin.ByCode(code)?.OrderList is not ushort order)
            {
                return result;
            }
            bid = order;
        }
        using var command = _layer.CreateQuery(
            "SELECT verse, word, CAST(ref AS BLOB), CAST(strong AS BLOB), conf, CAST(flags AS BLOB), CAST(source AS BLOB) FROM links WHERE book_id=?1 AND chapter=?2 ORDER BY verse, word",
            bid, (long)chapter);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new StrongLink(
                U16(reader.GetValue(0), "links.verse"),
                U16(reader.GetValue(1), "links.word"),
                ModuleReader.Utf8(reader.GetValue(2), "links.ref"),
                ModuleReader.Utf8(reader.GetValue(3), "links.strong"),
                U8(reader.GetValue(4), "links.conf"),
                ModuleReader.Utf8(reader.GetValue(5), "links.flags"),
                ModuleReader.Utf8(reader.GetValue(6), "links.source")));
        }
        return result;
    }

    /// <summary>Query keys, deduplicated (a whitespace-separated list of numbers is valid).</summary>
    public static List<StrongKey> StrongKeys(string query)
    {
        var keys = new List<StrongKey>();
        foreach (var part in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (StrongKey.TryParse(part, out var key) && !keys.Contains(key))
            {
                keys.Add(key);
            }
        }
        return keys;
    }

    /// <summary>The whitespace-separated cell (links/tokens/attrs strong) holds any of the query keys.</summary>
    public static bool StrongListHit(string list, IReadOnlyList<StrongKey> keys) =>
        list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Any(part => StrongKey.TryParse(part, out var stored) && keys.Any(q => q.Matches(stored)));

    /// <summary>
    /// Windowed reverse Strong search (Rust search_strong_window): canonical-order
    /// deduplicated verses, optional fast path, scan fallback for non-canonical layers
    /// only when the fast run came back empty at offset 0, then the fallback chain of
    /// strong_chain inside every scan (uW zero-padding, suffix → bare number).
    /// </summary>
    public static IReadOnlyList<StrongHit> SearchStrongWindow(
        ModuleReader module, string code, int offset, int limit, StrongLayerReader? layer = null)
    {
        // Rust offset.saturating_add(limit): long arithmetic + clamp — an overflowing
        // window must scan the corpus fully, never stop at the first row.
        var wantLong = (long)offset + limit;
        var want = wantLong > int.MaxValue ? int.MaxValue : wantLong < 0 ? 0 : (int)wantLong;
        var hits = StrongChain(module, code, want, layer, fast: true);
        if (hits.Count == 0 && offset == 0 && layer is { HasStrongFastPath: true })
        {
            // Non-canonical codes (`H430` for `H0430`) escape the index range; the scan
            // answers correctly at the price of speed (search.rs search_strong_window).
            hits = StrongChain(module, code, want, layer, fast: false);
            return hits.Skip(offset).Take(limit).ToList();
        }
        return hits.Skip(offset).Take(limit).ToList();
    }

    /// <summary>Chain of passes over the query keys with the uW and suffix fallbacks.</summary>
    private static List<StrongHit> StrongChain(ModuleReader module, string code, int limit, StrongLayerReader? layer, bool fast)
    {
        var keys = StrongKeys(code);
        if (keys.Count == 0)
        {
            return new List<StrongHit>();
        }
        var hits = StrongScan(module, keys, limit, layer, fast);
        if (hits.Count > 0)
        {
            return hits;
        }
        // uW padding: a five-digit number ending in zero may mean the classic number
        // plus '0' (`G15100` → `G1510`) — tried only after the exact key gave nothing.
        var alt = keys.Where(k => k.Number >= 10000 && k.Number % 10 == 0)
            .Select(k => StrongKey.Of(k.Prefix, k.Number / 10, k.Suffix)).ToList();
        if (alt.Count > 0)
        {
            hits = StrongScan(module, alt, limit, layer, fast);
            if (hits.Count > 0)
            {
                return hits;
            }
        }
        // Suffixless fallback: the markup may carry another letter of the same number.
        var plain = keys.Where(k => k.Suffix != ' ')
            .Select(k => StrongKey.Of(k.Prefix, k.Number, ' ')).ToList();
        if (plain.Count == 0)
        {
            return hits;
        }
        return StrongScan(module, plain, limit, layer, fast);
    }

    private sealed class Accumulator
    {
        public readonly HashSet<(string Book, ushort Chapter, ushort Verse)> Seen = new();
        public readonly List<(string Book, ushort Chapter, ushort Verse)> Coords = new();
        public readonly Dictionary<(string, ushort, ushort), List<ushort>> WordMarks = new();

        /// <summary>True when the limit is reached and the scan can stop.</summary>
        public bool Push(string book, ushort chapter, ushort verse, ushort? word, int limit)
        {
            var key = (book, chapter, verse);
            if (Seen.Add(key))
            {
                Coords.Add(key);
            }
            if (word is ushort w)
            {
                if (!WordMarks.TryGetValue(key, out var list))
                {
                    list = new List<ushort>();
                    WordMarks[key] = list;
                }
                list.Add(w);
            }
            return Coords.Count >= limit;
        }
    }

    private static List<StrongHit> StrongScan(ModuleReader module, List<StrongKey> keys, int limit, StrongLayerReader? layer, bool fast)
    {
        var acc = new Accumulator();
        if (layer is { HasLinks: true })
        {
            // links.book_id is the target module numbering (book_id = ord at build
            // time), so book codes resolve against the target module's books table.
            var bid2code = module.Books.ToDictionary(b => b.BookId, b => b.Code);
            var rows = fast && layer.HasStrongFastPath
                ? FastRows(layer._layer, keys)
                : ScanRows(layer._layer);
            foreach (var (bid, ch, v, w, list) in rows)
            {
                // verse=0 — superscriptions/headers: not in verses, hits are verse-based.
                if (v == 0 || !bid2code.TryGetValue(bid, out var book))
                {
                    continue;
                }
                if (StrongListHit(list, keys) && acc.Push(book, ch, v, w, limit))
                {
                    break;
                }
            }
        }
        else
        {
            ScanModuleOwnMarkup(module, keys, limit, acc);
        }

        var hits = new List<StrongHit>(acc.Coords.Count);
        foreach (var (book, ch, v) in acc.Coords)
        {
            string text;
            using (var command = module.CreateQuery(
                "SELECT CAST(v.text AS BLOB) FROM verses v JOIN books b ON b.book_id = v.book_id WHERE b.code = ?1 AND v.chapter = ?2 AND v.verse = ?3",
                book, (long)ch, (long)v))
            {
                text = command.ExecuteScalar() is byte[] bytes ? ModuleReader.Utf8(bytes, "verses.text") : string.Empty;
            }
            var norm = Normalize.ForSearch(TextTools.CollapseSpaces(text));
            string snippet;
            var words = new List<ushort>();
            if (acc.WordMarks.TryGetValue((book, ch, v), out var marks))
            {
                var ws = TextTools.Words(norm);
                var sb = new System.Text.StringBuilder(norm.Length + 8);
                for (var i = 0; i < ws.Count; i++)
                {
                    if (sb.Length > 0)
                    {
                        sb.Append(' ');
                    }
                    if (marks.Contains((ushort)i))
                    {
                        sb.Append('[').Append(ws[i]).Append(']');
                    }
                    else
                    {
                        sb.Append(ws[i]);
                    }
                }
                snippet = sb.ToString();
                words = marks.Distinct().OrderBy(x => x).ToList();
            }
            else
            {
                snippet = norm;
            }
            hits.Add(new StrongHit(book, ch, v, words, snippet));
        }
        return hits;
    }

    /// <summary>Rows of the scan path, in canonical (book_id, chapter, verse, word) order.</summary>
    private static List<(long Bid, ushort Chapter, ushort Verse, ushort Word, string Strong)> ScanRows(ModuleReader layer)
    {
        var rows = new List<(long, ushort, ushort, ushort, string)>();
        using var command = layer.CreateQuery(ScanSql);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add((reader.GetInt64(0), U16(reader.GetValue(1), "links.chapter"), U16(reader.GetValue(2), "links.verse"),
                U16(reader.GetValue(3), "links.word"), Convert.ToString(reader.GetValue(4)) ?? string.Empty));
        }
        return rows;
    }

    /// <summary>
    /// Rows of the fast path (search.rs strong_fast_rows): per key, GLOB patterns over
    /// the padded and the bare form (layers write both `H0430` and `H430`); a suffixed
    /// key needs two patterns per form — the single-number cell and the first-number
    /// cell followed by more (`H1254A *`). Non-first numbers of a cell arrive through
    /// links_extra. Merged in the same order the scan produces.
    /// </summary>
    private static List<(long Bid, ushort Chapter, ushort Verse, ushort Word, string Strong)> FastRows(ModuleReader layer, List<StrongKey> keys)
    {
        var rows = new List<(long, ushort, ushort, ushort, string)>();
        foreach (var key in keys)
        {
            var forms = new List<string>();
            if (key.Number < 1000)
            {
                forms.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{key.Prefix}{key.Number:0000}"));
                forms.Add($"{key.Prefix}{key.Number}");
            }
            else
            {
                forms.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{key.Prefix}{key.Number:0000}"));
            }
            var patterns = new List<string>();
            foreach (var form in forms)
            {
                if (key.Suffix == ' ')
                {
                    patterns.Add(form + "*");
                }
                else
                {
                    patterns.Add(form + key.Suffix);
                    patterns.Add(form + key.Suffix + " *");
                }
            }
            foreach (var pattern in patterns.Distinct())
            {
                foreach (var sql in new[] { FastLinksSql, FastExtraSql })
                {
                    using var command = layer.CreateQuery(sql, pattern);
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        rows.Add((reader.GetInt64(0), U16(reader.GetValue(1), "links.chapter"), U16(reader.GetValue(2), "links.verse"),
                            U16(reader.GetValue(3), "links.word"), Convert.ToString(reader.GetValue(4)) ?? string.Empty));
                    }
                }
            }
        }
        // Rust sort_by_key is stable; OrderBy preserves insertion order inside equal keys.
        return rows.OrderBy(r => r.Item1).ThenBy(r => r.Item2).ThenBy(r => r.Item3).ThenBy(r => r.Item4).ToList();
    }

    /// <summary>
    /// The module's own markup, first filled source wins even with zero matches in it
    /// (search.rs): token_pack blobs, tokens rows, span_pack attrs, spans rows.
    /// </summary>
    private static void ScanModuleOwnMarkup(ModuleReader module, List<StrongKey> keys, int limit, Accumulator acc)
    {
        if (XrefReader.HasRowsInOptionalTable(module, "token_pack"))
        {
            using var command = module.CreateQuery(
                "SELECT CAST(b.code AS BLOB), p.chapter, p.verse, p.blob FROM token_pack p JOIN books b ON b.book_id = p.book_id ORDER BY b.ord, p.chapter, p.verse");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var book = ModuleReader.Utf8(reader.GetValue(0), "books.code");
                var ch = U16(reader.GetValue(1), "token_pack.chapter");
                var v = U16(reader.GetValue(2), "token_pack.verse");
                var blob = reader.GetValue(3) as byte[] ?? throw ModuleException.BadFormat("token_pack.blob is not bytes");
                foreach (var token in DecodePackedTokens(blob))
                {
                    if (StrongListHit(token.Strong, keys) && acc.Push(book, ch, v, null, limit))
                    {
                        break;
                    }
                }
                if (acc.Coords.Count >= limit)
                {
                    break;
                }
            }
            return;
        }
        if (XrefReader.HasRowsInOptionalTable(module, "tokens"))
        {
            using var command = module.CreateQuery(
                "SELECT CAST(b.code AS BLOB), t.chapter, t.verse, CAST(t.strong AS BLOB) FROM tokens t JOIN books b ON b.book_id = t.book_id WHERE t.strong != '' ORDER BY b.ord, t.chapter, t.verse");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (StrongListHit(ModuleReader.Utf8(reader.GetValue(3), "tokens.strong"), keys)
                    && acc.Push(ModuleReader.Utf8(reader.GetValue(0), "books.code"), U16(reader.GetValue(1), "tokens.chapter"), U16(reader.GetValue(2), "tokens.verse"), null, limit))
                {
                    break;
                }
            }
            return;
        }
        if (XrefReader.HasRowsInOptionalTable(module, "span_pack"))
        {
            using var command = module.CreateQuery(
                "SELECT CAST(b.code AS BLOB), p.chapter, p.blob FROM span_pack p JOIN books b ON b.book_id = p.book_id ORDER BY b.ord, p.chapter, p.block");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var book = ModuleReader.Utf8(reader.GetValue(0), "books.code");
                var ch = U16(reader.GetValue(1), "span_pack.chapter");
                var blob = reader.GetValue(2) as byte[] ?? throw ModuleException.BadFormat("span_pack.blob is not bytes");
                foreach (var span in PackReader.DecodeSpans(blob))
                {
                    if (span.Verse is ushort v && StrongListHit(AttrAll(span.Attrs, "strong"), keys)
                        && acc.Push(book, ch, v, null, limit))
                    {
                        break;
                    }
                }
                if (acc.Coords.Count >= limit)
                {
                    break;
                }
            }
            return;
        }
        if (XrefReader.HasRowsInOptionalTable(module, "spans"))
        {
            using var command = module.CreateQuery(
                "SELECT CAST(b.code AS BLOB), s.chapter, s.verse, CAST(s.attrs AS BLOB) FROM spans s JOIN books b ON b.book_id = s.book_id WHERE s.kind = 't' AND s.verse IS NOT NULL AND s.attrs LIKE '%strong=%' ORDER BY b.ord, s.chapter, s.verse");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (StrongListHit(AttrAll(ModuleReader.Utf8(reader.GetValue(3), "spans.attrs"), "strong"), keys)
                    && acc.Push(ModuleReader.Utf8(reader.GetValue(0), "books.code"), U16(reader.GetValue(1), "spans.chapter"), U16(reader.GetValue(2), "spans.verse"), null, limit))
                {
                    break;
                }
            }
        }
    }

    /// <summary>All values of `key="…"` in a span attrs string, space-joined (Rust attr_all) — positional strong/morph pairing survives.</summary>
    public static string AttrAll(string attrs, string key)
    {
        var pattern = key + "=\"";
        var output = new System.Text.StringBuilder();
        var rest = attrs;
        while (true)
        {
            var i = rest.IndexOf(pattern, StringComparison.Ordinal);
            if (i < 0)
            {
                break;
            }
            var v = rest.Substring(i + pattern.Length);
            var j = v.IndexOf('"');
            if (j < 0)
            {
                break;
            }
            if (output.Length > 0)
            {
                output.Append(' ');
            }
            output.Append(v.Substring(0, j));
            rest = v.Substring(j + 1);
        }
        return output.ToString();
    }

    private readonly struct PackedToken
    {
        public string Strong { get; init; }
    }

    /// <summary>
    /// Minimal token_pack decode limited to the strong column (pack.rs decode_tokens
    /// layout: pool, count, then seq + five pool indexes per token). Kept private so
    /// PackReader.cs — owned by the M1 lane — stays untouched; failure modes identical.
    /// </summary>
    private static List<PackedToken> DecodePackedTokens(byte[] blob)
    {
        var r = new PackVarintReader(blob);
        var pool = r.Pool();
        var count = r.Varint();
        if (count > 100_000)
        {
            throw new System.IO.InvalidDataException("pack: entry count oversized");
        }
        var tokens = new List<PackedToken>((int)count);
        for (var i = 0; i < (int)count; i++)
        {
            r.Varint(); // seq
            r.PoolAt(pool, r.Varint()); // surface
            r.PoolAt(pool, r.Varint()); // lemma
            var strong = r.PoolAt(pool, r.Varint());
            r.PoolAt(pool, r.Varint()); // morph
            r.PoolAt(pool, r.Varint()); // gloss
            tokens.Add(new PackedToken { Strong = strong });
        }
        return tokens;
    }

    private static ushort U16(object value, string field)
    {
        var n = Convert.ToInt64(value);
        if (n < 0 || n > ushort.MaxValue)
        {
            throw ModuleException.BadFormat(field + " outside u16");
        }
        return (ushort)n;
    }

    private static byte U8(object value, string field)
    {
        var n = Convert.ToInt64(value);
        if (n < 0 || n > byte.MaxValue)
        {
            throw ModuleException.BadFormat(field + " outside u8");
        }
        return (byte)n;
    }
}
