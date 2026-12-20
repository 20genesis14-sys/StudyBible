using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>Structural target of one cross-reference (xrefs_pack blob, ADR 0023).</summary>
public sealed record XrefTarget(ushort Verse, VerseKey To, VerseKey? End, long Votes);

/// <summary>
/// Cross-reference reading beyond the shared text rows (ModuleReader.ReadXrefs):
/// structural targets from xrefs_pack blobs, optional xrefs_meta rows and the
/// shared-layer merge with verse-boundary conversion (Rust inject_layer_xrefs).
/// Oracle: crates/studybible-store/src/module.rs (xref_targets/xref_meta),
/// crates/studybible-store/src/pack.rs (encode_xrefs/decode_xrefs),
/// apps/studybible-flutter/rust/src/api/module.rs (inject_layer_xrefs, xref_target_labels).
/// </summary>
public sealed class XrefReader
{
    private const byte EndFlag = 1;
    private readonly ModuleReader _module;

    public XrefReader(ModuleReader module)
    {
        _module = module;
        HasXrefTargets = HasRowsInOptionalTable(module, "xrefs_pack");
    }

    /// <summary>xrefs_pack exists and holds rows (Rust has_pack semantics: an empty table is absent).</summary>
    public bool HasXrefTargets { get; }

    internal static bool HasRowsInOptionalTable(ModuleReader module, string table)
    {
        if (!TableExists(module, table))
        {
            return false;
        }
        using var rows = module.CreateQuery("SELECT count(*) FROM (SELECT 1 FROM " + table + " LIMIT 1)");
        return Convert.ToInt64(rows.ExecuteScalar() ?? 0L) > 0;
    }

    internal static bool TableExists(ModuleReader module, string table)
    {
        using var command = module.CreateQuery(
            "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name=?1", table);
        return Convert.ToInt64(command.ExecuteScalar() ?? 0L) > 0;
    }

    /// <summary>
    /// Structural targets of one chapter, ordered by source verse (Rust Module::xref_targets).
    /// Empty when the table is absent/empty or the book unknown. An invalid book code inside
    /// a blob is a corrupt-module error, mirroring ModuleError::BadFormat.
    /// </summary>
    public IReadOnlyList<XrefTarget> ReadXrefTargets(string bookCode, ushort chapter)
    {
        var result = new List<XrefTarget>();
        if (!HasXrefTargets || !_module.BookIds.TryGetValue(bookCode, out var bid))
        {
            return result;
        }
        using var command = _module.CreateQuery(
            "SELECT verse, blob FROM xrefs_pack WHERE book_id=?1 AND chapter=?2 ORDER BY verse", bid, (long)chapter);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var verse = U16(reader.GetValue(0), "xrefs_pack.verse");
            var blob = reader.GetValue(1) as byte[] ?? throw ModuleException.BadFormat("xrefs_pack.blob is not bytes");
            foreach (var entry in DecodeXrefs(blob))
            {
                var to = Point(entry.ToBook, entry.ToChapter, entry.ToVerse, entry.ToSeg);
                VerseKey? end = null;
                if (entry.EndBook is string eb && entry.EndChapter is ushort ec && entry.EndVerse is ushort ev && entry.EndSeg is byte es)
                {
                    // Deliberate oracle asymmetry (module.rs:1465-1471): the range end binds
                    // the Option directly — an invalid end book code is not an error, the
                    // target survives as a single verse with end: None.
                    end = PointOrNull(eb, ec, ev, es);
                }
                result.Add(new XrefTarget(verse, to, end, entry.Votes));
            }
        }
        return result;
    }

    private static VerseKey Point(string book, ushort chapter, ushort verse, byte segment)
    {
        if (!BookCode.TryCreate(book, out var code))
        {
            throw ModuleException.BadFormat("xrefs_pack: invalid book code");
        }
        return new VerseKey(code, chapter, verse, segment);
    }

    private static VerseKey? PointOrNull(string book, ushort chapter, ushort verse, byte segment) =>
        BookCode.TryCreate(book, out var code) ? new VerseKey(code, chapter, verse, segment) : null;

    /// <summary>
    /// JSON link-type metadata rows of one chapter (xrefs_meta, consensus layers).
    /// The table is additive: a layer without it reads as empty, mirroring the Rust
    /// prepare-or-empty fallback (`let Ok(mut st) = ... else return Ok(vec![])`).
    /// </summary>
    public IReadOnlyList<(ushort Verse, string Meta)> ReadXrefMeta(string bookCode, ushort chapter)
    {
        var result = new List<(ushort, string)>();
        if (!_module.BookIds.TryGetValue(bookCode, out var bid) || !TableExists(_module, "xrefs_meta"))
        {
            return result;
        }
        using var command = _module.CreateQuery(
            "SELECT verse, CAST(meta AS BLOB) FROM xrefs_meta WHERE book_id=?1 AND chapter=?2 ORDER BY verse", bid, (long)chapter);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add((U16(reader.GetValue(0), "xrefs_meta.verse"), ModuleReader.Utf8(reader.GetValue(1), "xrefs_meta.meta")));
        }
        return result;
    }

    /// <summary>
    /// Merge the shared xref layer into the chapter grid of the target module
    /// (Rust inject_layer_xrefs): source coordinates convert eng → the module
    /// versification; only conversions landing inside the same book/chapter survive
    /// (verse-boundary semantics — a Psalm boundary shift can push a source verse
    /// out of the chapter, and it is dropped). Structural targets win over legacy
    /// text rows; labels are English-profile references, ranges join with '-' inside
    /// one chapter and with ' – ' across books/chapters.
    /// </summary>
    public static IReadOnlyList<(ushort Verse, string Text)> MergeLayerXrefs(
        ModuleReader layer, string targetVersification, string bookCode, ushort chapter)
    {
        var result = new List<(ushort, string)>();
        var eng = Versification.Builtin("eng");
        var dst = Versification.Builtin(targetVersification);
        if (eng == null || dst == null || !BookCode.TryCreate(bookCode, out var code))
        {
            return result;
        }
        var reader = new XrefReader(layer);
        var byVerse = new SortedDictionary<ushort, List<string>>();
        if (reader.HasXrefTargets)
        {
            foreach (var target in reader.ReadXrefTargets(bookCode, chapter))
            {
                foreach (var mk in eng.Convert(dst, new VerseKey(code, chapter, target.Verse)))
                {
                    if (mk.Book != code || mk.Chapter != chapter)
                    {
                        continue;
                    }
                    if (!byVerse.TryGetValue(mk.Verse, out var list))
                    {
                        list = new List<string>();
                        byVerse[mk.Verse] = list;
                    }
                    foreach (var label in TargetLabels(eng, dst, target))
                    {
                        if (!list.Contains(label))
                        {
                            list.Add(label);
                        }
                    }
                }
            }
        }
        else
        {
            foreach (var (verse, text) in layer.ReadXrefs(bookCode, chapter))
            {
                foreach (var mk in eng.Convert(dst, new VerseKey(code, chapter, verse)))
                {
                    if (mk.Book == code && mk.Chapter == chapter)
                    {
                        if (!byVerse.TryGetValue(mk.Verse, out var list))
                        {
                            list = new List<string>();
                            byVerse[mk.Verse] = list;
                        }
                        list.Add(text);
                    }
                }
            }
        }
        foreach (var (verse, texts) in byVerse)
        {
            result.Add((verse, string.Join("; ", texts)));
        }
        return result;
    }

    /// <summary>Display labels of one target in the destination versification (Rust xref_target_labels).</summary>
    public static IReadOnlyList<string> TargetLabels(Versification eng, Versification dst, XrefTarget target)
    {
        var endKeys = target.End is VerseKey e ? eng.Convert(dst, e) : new List<VerseKey>();
        var labels = new List<string>();
        foreach (var tk in eng.Convert(dst, target.To))
        {
            var label = FormatRefKey(tk);
            if (endKeys.Count > 0)
            {
                var ek = endKeys[endKeys.Count - 1];
                label += ek.Book == tk.Book && ek.Chapter == tk.Chapter
                    ? "-" + ek.Verse.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : " \u2013 " + FormatRefKey(ek);
            }
            labels.Add(label);
        }
        return labels;
    }

    /// <summary>`Ps 22:16b` — English-profile book name, segment letter appended (Rust fmt_ref_key).</summary>
    private static string FormatRefKey(VerseKey key)
    {
        var abbr = BookCatalog.Builtin.ByCode(key.Book)?.Abbr(NameProfile.English) ?? string.Empty;
        var text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{abbr} {key.Chapter}:{key.Verse}");
        if (key.Segment > 0)
        {
            text += (char)('a' + key.Segment - 1);
        }
        return text;
    }

    /// <summary>One decoded entry of an xrefs_pack blob before book-code validation.</summary>
    public readonly struct PackedXrefEntry
    {
        public string ToBook { get; init; }
        public ushort ToChapter { get; init; }
        public ushort ToVerse { get; init; }
        public byte ToSeg { get; init; }
        public string? EndBook { get; init; }
        public ushort? EndChapter { get; init; }
        public ushort? EndVerse { get; init; }
        public byte? EndSeg { get; init; }
        public long Votes { get; init; }
    }

    /// <summary>
    /// Decode an xrefs_pack blob (pack.rs decode_xrefs): string pool, entry count,
    /// then per entry a flags byte, target coordinates through the pool and optional
    /// range end when flag 1 is set. Same failure modes as the Rust decoder.
    /// TEMPORARY INTEGRATION DUPLICATE — the M1 lane owns PackReader.DecodeXrefs
    /// (mito/stage2-module-store) with Rust-golden tests for this exact format.
    /// At branch integration this method must be replaced by the PackReader contract;
    /// the adapter is confined to this one method, so the swap is mechanical.
    /// Tracked in архив: plans/DOTNET-STAGE2-LAYERS-INDEX-XREF-2026-12-20.md.
    /// </summary>
    public static List<PackedXrefEntry> DecodeXrefs(byte[] blob)
    {
        var r = new PackVarintReader(blob);
        var pool = r.Pool();
        var count = r.Varint();
        if (count > 100_000)
        {
            throw new InvalidDataException("pack: entry count oversized");
        }
        var entries = new List<PackedXrefEntry>((int)count);
        for (var i = 0; i < (int)count; i++)
        {
            var flags = r.Byte();
            var toBook = r.PoolAt(pool, r.Varint());
            var toChapter = (ushort)r.Varint();
            var toVerse = (ushort)r.Varint();
            var toSeg = (byte)r.Varint();
            string? endBook = null;
            ushort? endChapter = null;
            ushort? endVerse = null;
            byte? endSeg = null;
            if ((flags & EndFlag) != 0)
            {
                endBook = r.PoolAt(pool, r.Varint());
                endChapter = (ushort)r.Varint();
                endVerse = (ushort)r.Varint();
                endSeg = (byte)r.Varint();
            }
            entries.Add(new PackedXrefEntry
            {
                ToBook = toBook,
                ToChapter = toChapter,
                ToVerse = toVerse,
                ToSeg = toSeg,
                EndBook = endBook,
                EndChapter = endChapter,
                EndVerse = endVerse,
                EndSeg = endSeg,
                Votes = (long)r.Varint(),
            });
        }
        return entries;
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
}

/// <summary>
/// LEB128 varint + string-pool reader shared by the layer/index blob decoders.
/// Byte-identical failure modes with the pack.rs Reader (truncated blob, 64-bit
/// overflow, oversized pool, non-UTF-8 string, bad pool index).
/// </summary>
internal ref struct PackVarintReader
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly ReadOnlySpan<byte> _buf;
    public int Pos;

    public PackVarintReader(ReadOnlySpan<byte> buf) => _buf = buf;

    public ulong Varint()
    {
        ulong v = 0;
        var shift = 0;
        while (true)
        {
            if (Pos >= _buf.Length)
            {
                throw new InvalidDataException("pack: truncated blob");
            }
            var b = _buf[Pos++];
            if (shift == 63 && b > 1)
            {
                throw new InvalidDataException("pack: varint over 64 bits");
            }
            v |= (ulong)(b & 0x7f) << shift;
            if ((b & 0x80) == 0)
            {
                return v;
            }
            shift += 7;
        }
    }

    public byte Byte()
    {
        if (Pos >= _buf.Length)
        {
            throw new InvalidDataException("pack: truncated blob");
        }
        return _buf[Pos++];
    }

    public string[] Pool()
    {
        var count = Varint();
        if (count > 1_000_000)
        {
            throw new InvalidDataException("pack: string pool oversized");
        }
        var pool = new string[(int)count];
        for (var i = 0; i < pool.Length; i++)
        {
            var len64 = Varint();
            if (len64 > int.MaxValue || (long)Pos + (int)len64 > _buf.Length)
            {
                throw new InvalidDataException("pack: string beyond blob end");
            }
            var len = (int)len64;
            try
            {
                pool[i] = StrictUtf8.GetString(_buf.Slice(Pos, len)).Normalize(NormalizationForm.FormC);
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException("pack: string is not UTF-8");
            }
            Pos += len;
        }
        return pool;
    }

    public string PoolAt(string[] pool, ulong index)
    {
        if (index >= (ulong)pool.Length)
        {
            throw new InvalidDataException($"pack: pool index {index}");
        }
        return pool[index];
    }
}
