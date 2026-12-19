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

        public byte Byte()
        {
            if (Pos >= _buf.Length)
            {
                throw new InvalidDataException("pack: truncated blob");
            }
            return _buf[Pos++];
        }
    }

    public static List<PackedSpan> DecodeSpans(byte[] blob) => DecodeSpans(blob.AsSpan());

    public static List<PackedSpan> DecodeSpans(ReadOnlySpan<byte> blob)
    {
        var r = new Reader(blob);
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
        var entryCount = r.Varint();
        if (entryCount > 100_000)
        {
            throw new InvalidDataException("pack: entry count oversized");
        }
        string PoolAt(ulong idx)
        {
            if (idx >= (ulong)pool.Length)
            {
                throw new InvalidDataException($"pack: pool index {idx}");
            }
            return pool[idx];
        }
        var entries = new List<PackedSpan>((int)entryCount);
        for (var i = 0; i < (int)entryCount; i++)
        {
            var flags = r.Byte();
            var seq = (ushort)r.Varint();
            ushort? verse = null;
            uint? start = null;
            uint? len = null;
            if ((flags & VerseFlag) != 0)
            {
                verse = (ushort)r.Varint();
            }
            if ((flags & SliceFlag) != 0)
            {
                start = (uint)r.Varint();
                len = (uint)r.Varint();
            }
            var style = PoolAt(r.Varint());
            var attrs = PoolAt(r.Varint());
            var text = string.Empty;
            if ((flags & TextFlag) != 0)
            {
                text = PoolAt(r.Varint());
            }
            entries.Add(new PackedSpan { Seq = seq, Verse = verse, Start = start, Len = len, Style = style, Attrs = attrs, Text = text });
        }
        return entries;
    }
}
