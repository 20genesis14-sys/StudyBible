using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace StudyBible.Data;

/// <summary>One decoded t-span entry of a span_pack blob (format map §6).</summary>
public readonly struct PackedSpan
{
    public ushort Seq { get; init; }
    public ushort? Verse { get; init; }
    public uint? Start { get; init; }
    public uint? Len { get; init; }
    public string Style { get; init; }
    public string Attrs { get; init; }
    public string Text { get; init; }
}

/// <summary>One decoded token of a token_pack blob (ADR 0022, pack.rs PackedToken).</summary>
public readonly struct PackedToken
{
    public ushort Seq { get; init; }
    public string Surface { get; init; }
    public string Lemma { get; init; }
    public string Strong { get; init; }
    public string Morph { get; init; }
    public string Gloss { get; init; }
}

/// <summary>One decoded token→span map entry of an align_pack blob (ADR 0022).</summary>
public readonly struct PackedAlign
{
    public ushort TokenSeq { get; init; }
    public ushort Block { get; init; }
    public ushort Span { get; init; }
}

/// <summary>
/// One decoded structural xref target of an xrefs_pack blob (ADR 0023/0022):
/// canonical coordinate (book code, chapter, verse, segment) plus optional range end.
/// </summary>
public readonly struct PackedXref
{
    public string ToBook { get; init; }
    public ushort ToChapter { get; init; }
    public ushort ToVerse { get; init; }
    public byte ToSegment { get; init; }
    public string? EndBook { get; init; }
    public ushort? EndChapter { get; init; }
    public ushort? EndVerse { get; init; }
    public byte? EndSegment { get; init; }
    public long Votes { get; init; }
}

/// <summary>
/// LEB128 pack-blob decoder (format map §5/§6): unsigned varints, a per-blob
/// string pool, then entry records. Same failure modes as the Rust decoder:
/// truncated blobs, non-UTF-8 strings, bad pool indexes, oversized varints.
/// </summary>
public static class PackReader
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private const byte VerseFlag = 1;
    private const byte SliceFlag = 2;
    private const byte TextFlag = 4;
    private const byte XrefEndFlag = 1;

    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _buf;
        public int Pos;

        public Reader(ReadOnlySpan<byte> buf) => _buf = buf;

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

        public byte U8()
        {
            var v = Varint();
            if (v > byte.MaxValue)
            {
                throw new InvalidDataException($"pack: value {v} exceeds u8");
            }
            return (byte)v;
        }

        public ushort U16()
        {
            var v = Varint();
            if (v > ushort.MaxValue)
            {
                throw new InvalidDataException($"pack: value {v} exceeds u16");
            }
            return (ushort)v;
        }

        public uint U32()
        {
            var v = Varint();
            if (v > uint.MaxValue)
            {
                throw new InvalidDataException($"pack: value {v} exceeds u32");
            }
            return (uint)v;
        }

        public byte Byte()
        {
            if (Pos >= _buf.Length)
            {
                throw new InvalidDataException("pack: truncated blob");
            }
            return _buf[Pos++];
        }
    }

    private static string[] ReadPool(ref Reader r, ReadOnlySpan<byte> blob)
    {
        var poolCount = r.Varint();
        if (poolCount > 1_000_000)
        {
            throw new InvalidDataException("pack: string pool oversized");
        }
        var pool = new string[(int)poolCount];
        for (var i = 0; i < pool.Length; i++)
        {
            var len64 = r.Varint();
            if (len64 > int.MaxValue || (long)r.Pos + (int)len64 > blob.Length)
            {
                throw new InvalidDataException("pack: string beyond blob end");
            }
            var len = (int)len64;
            try
            {
                pool[i] = StrictUtf8.GetString(blob.Slice(r.Pos, len)).Normalize(NormalizationForm.FormC);
            }
            catch (DecoderFallbackException)
            {
                throw new InvalidDataException("pack: string is not UTF-8");
            }
            r.Pos += len;
        }
        return pool;
    }

    private static uint ReadEntryCount(ref Reader r)
    {
        var entryCount = r.Varint();
        if (entryCount > 100_000)
        {
            throw new InvalidDataException("pack: entry count oversized");
        }
        return (uint)entryCount;
    }

    private static string PoolAt(string[] pool, ulong idx)
    {
        if (idx >= (ulong)pool.Length)
        {
            throw new InvalidDataException($"pack: pool index {idx}");
        }
        return pool[idx];
    }

    public static List<PackedSpan> DecodeSpans(byte[] blob) => DecodeSpans(blob.AsSpan());

    public static List<PackedSpan> DecodeSpans(ReadOnlySpan<byte> blob)
    {
        var r = new Reader(blob);
        var pool = ReadPool(ref r, blob);
        var entryCount = ReadEntryCount(ref r);
        var entries = new List<PackedSpan>((int)entryCount);
        for (var i = 0; i < (int)entryCount; i++)
        {
            var flags = r.Byte();
            var seq = r.U16();
            ushort? verse = null;
            uint? start = null;
            uint? len = null;
            if ((flags & VerseFlag) != 0)
            {
                verse = r.U16();
            }
            if ((flags & SliceFlag) != 0)
            {
                start = r.U32();
                len = r.U32();
            }
            var style = PoolAt(pool, r.Varint());
            var attrs = PoolAt(pool, r.Varint());
            var text = string.Empty;
            if ((flags & TextFlag) != 0)
            {
                text = PoolAt(pool, r.Varint());
            }
            entries.Add(new PackedSpan { Seq = seq, Verse = verse, Start = start, Len = len, Style = style, Attrs = attrs, Text = text });
        }
        return entries;
    }

    /// <summary>Decode the tokens of one verse (pack.rs decode_tokens): seq plus five pooled strings each.</summary>
    public static List<PackedToken> DecodeTokens(byte[] blob) => DecodeTokens(blob.AsSpan());

    public static List<PackedToken> DecodeTokens(ReadOnlySpan<byte> blob)
    {
        var r = new Reader(blob);
        var pool = ReadPool(ref r, blob);
        var entryCount = ReadEntryCount(ref r);
        var entries = new List<PackedToken>((int)entryCount);
        for (var i = 0; i < (int)entryCount; i++)
        {
            entries.Add(new PackedToken
            {
                Seq = r.U16(),
                Surface = PoolAt(pool, r.Varint()),
                Lemma = PoolAt(pool, r.Varint()),
                Strong = PoolAt(pool, r.Varint()),
                Morph = PoolAt(pool, r.Varint()),
                Gloss = PoolAt(pool, r.Varint()),
            });
        }
        return entries;
    }

    /// <summary>Decode the alignment of one verse (pack.rs decode_align): numbers only, the pool is empty.</summary>
    public static List<PackedAlign> DecodeAlign(byte[] blob) => DecodeAlign(blob.AsSpan());

    public static List<PackedAlign> DecodeAlign(ReadOnlySpan<byte> blob)
    {
        var r = new Reader(blob);
        ReadPool(ref r, blob);
        var entryCount = ReadEntryCount(ref r);
        var entries = new List<PackedAlign>((int)entryCount);
        for (var i = 0; i < (int)entryCount; i++)
        {
            entries.Add(new PackedAlign
            {
                TokenSeq = r.U16(),
                Block = r.U16(),
                Span = r.U16(),
            });
        }
        return entries;
    }

    /// <summary>Decode the structural xref targets of one verse (pack.rs decode_xrefs, variant B).</summary>
    public static List<PackedXref> DecodeXrefs(byte[] blob) => DecodeXrefs(blob.AsSpan());

    public static List<PackedXref> DecodeXrefs(ReadOnlySpan<byte> blob)
    {
        var r = new Reader(blob);
        var pool = ReadPool(ref r, blob);
        var entryCount = ReadEntryCount(ref r);
        var entries = new List<PackedXref>((int)entryCount);
        for (var i = 0; i < (int)entryCount; i++)
        {
            var flags = r.Byte();
            var toBook = PoolAt(pool, r.Varint());
            var toChapter = r.U16();
            var toVerse = r.U16();
            var toSegment = r.U8();
            string? endBook = null;
            ushort? endChapter = null;
            ushort? endVerse = null;
            byte? endSegment = null;
            if ((flags & XrefEndFlag) != 0)
            {
                endBook = PoolAt(pool, r.Varint());
                endChapter = r.U16();
                endVerse = r.U16();
                endSegment = r.U8();
            }
            entries.Add(new PackedXref
            {
                ToBook = toBook,
                ToChapter = toChapter,
                ToVerse = toVerse,
                ToSegment = toSegment,
                EndBook = endBook,
                EndChapter = endChapter,
                EndVerse = endVerse,
                EndSegment = endSegment,
                Votes = (long)r.Varint(),
            });
        }
        return entries;
    }
}
