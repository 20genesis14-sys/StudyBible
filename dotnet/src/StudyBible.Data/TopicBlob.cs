using System;
using System.Collections.Generic;

namespace StudyBible.Data;

/// <summary>
/// Binary codecs of the semantic-vec topic module (oracle:
/// apps/studybible-flutter/rust/src/api/semantic.rs:35-112). Posting blobs are
/// LEB128 delta verse/term ids each followed by a u8 weight; vector blobs are
/// a little-endian f32 scale (divided by 127) followed by dim int8 lanes.
/// </summary>
public static class TopicBlob
{
    /// <summary>LEB128 unsigned varint at pos, advancing it (semantic.rs:35-47).</summary>
    public static long Rvarint(byte[] data, ref int pos)
    {
        var shift = 0;
        long val = 0;
        while (true)
        {
            var b = data[pos];
            pos++;
            val |= (long)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return val;
            }
            shift += 7;
        }
    }

    /// <summary>Posting blob → (id with accumulated delta, weight 0..255) pairs (semantic.rs:50-61).</summary>
    public static List<(long Id, long Weight)> DecodePairs(byte[] blob)
    {
        var result = new List<(long, long)>();
        long prev = 0;
        var pos = 0;
        while (pos < blob.Length)
        {
            prev += Rvarint(blob, ref pos);
            var w = blob[pos];
            pos++;
            result.Add((prev, w));
        }
        return result;
    }

    /// <summary>int8-quantized vector with per-vector scale → f32 lanes (semantic.rs:81-92); null when short.</summary>
    public static float[]? Dequant(byte[] blob, int dim)
    {
        if (blob.Length < 4 + dim)
        {
            return null;
        }
        var scale = BitConverter.ToSingle(blob, 0) / 127.0f;
        var v = new float[dim];
        for (var i = 0; i < dim; i++)
        {
            v[i] = (sbyte)blob[4 + i] * scale;
        }
        return v;
    }

    /// <summary>Dot product of a query vector with an int8 row without materializing it (semantic.rs:101-112); null when short.</summary>
    public static float? DotQuant(float[] q, byte[] blob)
    {
        var dim = q.Length;
        if (blob.Length < 4 + dim)
        {
            return null;
        }
        var scale = BitConverter.ToSingle(blob, 0) / 127.0f;
        var acc = 0.0f;
        for (var i = 0; i < dim; i++)
        {
            acc += q[i] * (sbyte)blob[4 + i];
        }
        return acc * scale;
    }

    /// <summary>Cosine of two L2-normed vectors, i.e. the plain dot product (semantic.rs:94-97).</summary>
    public static float Cosine(float[] a, float[] b)
    {
        var acc = 0.0f;
        for (var i = 0; i < a.Length; i++)
        {
            acc += a[i] * b[i];
        }
        return acc;
    }
}
