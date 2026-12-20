using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>One morpheme of an original-language word from the thin step-orig index (ADR 0032).</summary>
public sealed record OrigToken(string Strong, string Morph, string Lemma, string Gloss, string Eid, string Sns);

/// <summary>One occurrence verse of an original-index posting window (Rust SearchHitInfo).</summary>
public sealed record OrigOccurrence(string Book, long Chapter, long Verse, string Snippet);

/// <summary>
/// Thin original-language index reader (step-orig-idx, ADR 0032): per-verse varint
/// rows [wnum, lemma, strong, morph, gloss, eid, sns] in idx_fwd (dictionary ids,
/// 0 = empty), delta-varint posting lists in idx_post, dictionaries in idx_dict,
/// the token→verse map in idx_off. Coordinates are the eng versification of
/// step-orig; snippets are taken from an open translation after verse conversion.
/// Oracle: apps/studybible-flutter/rust/src/api/orig_idx.rs and
/// tools/strongs/orig/build_orig_idx.py (writer-side schema).
///
/// Absent-vs-corrupt contract: missing rows or missing optional idx tables read as
/// legal empty results (Rust query_row(...).ok()); a missing idx_off table reached
/// through a live posting is a corrupt-index error (prepare failure propagates),
/// and a truncated/malformed blob is a BadFormat error here — the Rust original
/// panics inside its unchecked indexer, which C# never reproduces (deviation,
/// documented in the lane journal).
/// </summary>
public sealed class OriginalIndexReader
{
    /// <summary>Indexed posting fields (Rust POST_FIELDS).</summary>
    public static readonly string[] PostFields = { "strong", "morph", "lemma", "sns", "eid" };

    private readonly ModuleReader _idx;

    public OriginalIndexReader(ModuleReader idx) => _idx = idx;

    /// <summary>wid `Gen.1.1#03` → (catalog order_list book_id, chapter, verse, word number string); null when malformed.</summary>
    public static (ushort BookId, long Chapter, long Verse, string WordNumber)? ParseWid(string wid)
    {
        var hash = wid.IndexOf('#');
        if (hash < 0)
        {
            return null;
        }
        var refPart = wid.Substring(0, hash);
        var wnum = wid.Substring(hash + 1);
        var parts = refPart.Split('.');
        if (parts.Length < 3
            || !long.TryParse(parts[1], out var ch)
            || !long.TryParse(parts[2], out var vs)
            || !BookCode.TryCreate(parts[0].ToUpperInvariant(), out var code)
            || BookCatalog.Builtin.ByCode(code)?.OrderList is not ushort bid)
        {
            return null;
        }
        return (bid, ch, vs, wnum);
    }

    private string? DictText(string field, long vid)
    {
        using var command = _idx.CreateQuery(
            "SELECT CAST(text AS BLOB) FROM idx_dict WHERE field=?1 AND vid=?2", field, vid);
        return command.ExecuteScalar() is byte[] bytes ? ModuleReader.Utf8(bytes, "idx_dict.text") : null;
    }

    /// <summary>
    /// Morphemes of one wid (Rust orig_tokens): the idx_fwd blob rows whose wnum
    /// dictionary entry matches; rows with wnum id 0 are skipped. Empty when the
    /// verse or the wid is not found — also when the idx tables are absent.
    /// </summary>
    public IReadOnlyList<OrigToken> ReadOrigTokens(string wid)
    {
        var result = new List<OrigToken>();
        if (ParseWid(wid) is not (ushort bid, long ch, long vs, string wnum))
        {
            throw ModuleException.BadFormat($"wid `{wid}`");
        }
        byte[]? blob;
        using (var command = _idx.CreateQuery(
            "SELECT blob FROM idx_fwd WHERE book_id=?1 AND chapter=?2 AND verse=?3", (long)bid, ch, vs))
        {
            try
            {
                blob = command.ExecuteScalar() as byte[];
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                return result; // no idx_fwd table — the Rust .ok() swallow reads as empty
            }
        }
        if (blob == null)
        {
            return result;
        }
        var r = new PackVarintReader(blob);
        var count = r.Varint();
        string Text(string field, long vid) => vid == 0 ? string.Empty : DictText(field, vid) ?? string.Empty;
        for (var i = 0; i < (long)count; i++)
        {
            var row = new long[7];
            for (var j = 0; j < 7; j++)
            {
                row[j] = (long)r.Varint();
            }
            if (row[0] == 0)
            {
                continue;
            }
            var wn = DictText("wnum", row[0]);
            if (wn == null || wn != wnum)
            {
                continue;
            }
            result.Add(new OrigToken(
                Text("strong", row[2]),
                Text("morph", row[3]),
                Text("lemma", row[1]),
                Text("gloss", row[4]),
                Text("eid", row[5]),
                Text("sns", row[6])));
        }
        return result;
    }

    /// <summary>
    /// Delta-varint posting list → token ordinals (Rust decode_post goldens:
    /// [5] → [5], [5 0x85 0x01] → [5, 138], [] → []).
    /// </summary>
    public static List<ulong> DecodePostings(byte[] blob)
    {
        var result = new List<ulong>();
        var r = new PackVarintReader(blob);
        ulong prev = 0;
        while (r.Pos < blob.Length)
        {
            prev += r.Varint();
            result.Add(prev);
        }
        return result;
    }

    private readonly struct VerseOff
    {
        public ushort BookId { get; init; }
        public long Chapter { get; init; }
        public long Verse { get; init; }
        public long First { get; init; }
        public long Count { get; init; }
    }

    /// <summary>idx_off rows ordered by first; a missing table here is the corrupt-index error path.</summary>
    private List<VerseOff> VerseOffsets()
    {
        var rows = new List<VerseOff>();
        using var command = _idx.CreateQuery("SELECT book_id, chapter, verse, first, n FROM idx_off ORDER BY first");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new VerseOff
            {
                BookId = (ushort)reader.GetInt64(0),
                Chapter = reader.GetInt64(1),
                Verse = reader.GetInt64(2),
                First = reader.GetInt64(3),
                Count = reader.GetInt64(4),
            });
        }
        return rows;
    }

    /// <summary>Verse of a token ordinal: last offset row with first ≤ token, in range (Rust verse_of_token).</summary>
    private static (ushort BookId, long Chapter, long Verse)? VerseOfToken(List<VerseOff> offsets, ulong token)
    {
        var t = (long)token;
        var idx = offsets.Count;
        // partition_point(first <= t) == count of leading rows satisfying the predicate.
        var lo = 0;
        var hi = offsets.Count;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (offsets[mid].First <= t)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }
        idx = lo;
        if (idx == 0)
        {
            return null;
        }
        var o = offsets[idx - 1];
        return t < o.First + o.Count ? (o.BookId, o.Chapter, o.Verse) : null;
    }

    /// <summary>
    /// Occurrence verses of one posting field/value with snippets of an open
    /// translation (Rust occurrences_from_idx): unknown field is a caller error;
    /// missing dictionary value or posting is a legal empty result; verse 0
    /// (superscriptions) never ships — it opens no navigation; adjacent tokens of
    /// one verse deduplicate; eng coordinates convert into the translation
    /// versification before the snippet lookup.
    /// </summary>
    public IReadOnlyList<OrigOccurrence> Occurrences(
        string field, string value, int offset, int limit, ModuleReader? translation = null)
    {
        if (Array.IndexOf(PostFields, field) < 0)
        {
            throw new ArgumentException($"field `{field}` is not indexed", nameof(field));
        }
        var result = new List<OrigOccurrence>();
        long? vid = null;
        byte[]? blob = null;
        try
        {
            using (var command = _idx.CreateQuery(
                "SELECT vid FROM idx_dict WHERE field=?1 AND text=?2", field, value))
            {
                vid = command.ExecuteScalar() is long v ? v : null;
            }
            if (vid == null)
            {
                return result;
            }
            using (var command = _idx.CreateQuery(
                "SELECT blob FROM idx_post WHERE field=?1 AND vid=?2", field, vid.Value))
            {
                blob = command.ExecuteScalar() as byte[];
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            return result; // absent idx tables — the Rust .ok() swallow reads as empty
        }
        if (blob == null)
        {
            return result;
        }

        var offsets = VerseOffsets();
        var codes = new Dictionary<long, string>();
        using (var command = _idx.CreateQuery("SELECT book_id, CAST(code AS BLOB) FROM books"))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                codes[reader.GetInt64(0)] = ModuleReader.Utf8(reader.GetValue(1), "books.code");
            }
        }

        var verses = new List<(ushort BookId, long Chapter, long Verse)>();
        foreach (var token in DecodePostings(blob))
        {
            if (VerseOfToken(offsets, token) is not (ushort, long, long) v)
            {
                continue;
            }
            if (v.Item3 == 0)
            {
                continue; // superscriptions are outside navigation
            }
            if (verses.Count == 0 || verses[verses.Count - 1] != v)
            {
                verses.Add(v);
            }
        }

        var targetVrs = translation?.Meta.Versification ?? "eng";
        var eng = Versification.Builtin("eng");
        var target = targetVrs == "eng" ? null : Versification.Builtin(targetVrs);

        foreach (var (bid, ch, vs) in verses.Skip(offset).Take(limit))
        {
            var code = codes.TryGetValue(bid, out var c) ? c : string.Empty;
            var snippet = string.Empty;
            var tch = ch;
            var tvs = vs;
            if (translation != null && BookCode.TryCreate(code, out var bcode))
            {
                var key = new VerseKey(bcode, (ushort)Math.Min(ch, ushort.MaxValue), (ushort)Math.Min(vs, ushort.MaxValue));
                var keys = eng != null && target != null ? eng.Convert(target, key) : new List<VerseKey> { key };
                foreach (var k in keys)
                {
                    var lookupBid = BookCatalog.Builtin.ByCode(k.Book)?.OrderList is ushort ol ? (long)ol : bid;
                    string? text = null;
                    using (var command = translation.CreateQuery(
                        "SELECT CAST(text AS BLOB) FROM verses WHERE book_id=?1 AND chapter=?2 AND verse=?3",
                        lookupBid, (long)k.Chapter, (long)k.Verse))
                    {
                        if (command.ExecuteScalar() is byte[] bytes)
                        {
                            text = ModuleReader.Utf8(bytes, "verses.text");
                        }
                    }
                    if (text != null)
                    {
                        tch = k.Chapter;
                        tvs = k.Verse;
                        snippet = text;
                        break;
                    }
                }
            }
            result.Add(new OrigOccurrence(code, tch, tvs, snippet));
        }
        return result;
    }
}
