using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
using StudyBible.Core;
using ZstdSharp;

namespace StudyBible.Data;

/// <summary>
/// SBZ1 container reader (format map §1): 4-byte magic "SBZ1", one codec byte
/// (0 = zstd, level 19, no dictionary, 8 MiB window), then the compressed payload
/// which decompresses to exactly one SQLite .sb image. Decompression is streaming
/// with small pooled chunks so module bytes are never duplicated in managed memory.
/// </summary>
public static class Sbz
{
    /// <summary>Rust reader refuses decompressed modules above 1 GiB — same ceiling.</summary>
    public const long MaxUnpacked = 1L << 30;

    public const uint ApplicationId = 0x53424d31; // "SBM1"

    /// <summary>True when the stream starts with the SBZ1 or SBZ2 magic (reads and restores position).</summary>
    public static bool IsSbz(Stream stream)
    {
        if (!stream.CanSeek)
        {
            throw new ArgumentException("module stream must be seekable", nameof(stream));
        }
        var pos = stream.Position;
        Span<byte> magic = stackalloc byte[5];
        var read = ReadHeader(stream, magic);
        stream.Position = pos;
        return read == 5 && magic[0] == (byte)'S' && magic[1] == (byte)'B' && magic[2] == (byte)'Z'
            && (magic[3] == (byte)'1' || magic[3] == (byte)'2');
    }

    // SBZ2 header layout (ADR 0048), fixed 40 bytes:
    //   0-3  magic "SBZ2"
    //   4    codec id (0 = zstd, 1 = brotli — same numbering as SBZ1)
    //   5    flags (bit0 = keyed publisher MAC; 0 in all current writers)
    //   6-7  reserved, must be zero
    //   8-39 BLAKE3 digest (32 bytes) of the uncompressed .sb payload
    public const int Sbz2HeaderLen = 40;
    public const int Sbz2DigestOffset = 8;
    public const int Sbz2DigestLen = 32;

    /// <summary>
    /// Decompress a .sbz stream into <paramref name="output"/> with ArrayPool-backed
    /// chunks. Streams positioned at the SBZ1 magic or at raw SQLite bytes (passed
    /// through unchanged — a plain .sb needs no codec).
    /// </summary>
    public static void Unpack(Stream input, Stream output)
    {
        Span<byte> head = stackalloc byte[5];
        var read = ReadHeader(input, head);
        if (read < 5)
        {
            throw new InvalidDataException("module: file smaller than the SBZ1 header");
        }
        bool isSbz1 = head[0] == (byte)'S' && head[1] == (byte)'B' && head[2] == (byte)'Z' && head[3] == (byte)'1';
        bool isSbz2 = head[0] == (byte)'S' && head[1] == (byte)'B' && head[2] == (byte)'Z' && head[3] == (byte)'2';
        if (!isSbz1 && !isSbz2)
        {
            // Plain .sb: pass the already-read prefix through, then the rest. This
            // works for non-seekable streams too.
            output.Write(head[..read]);
            CopyPooled(input, output, long.MaxValue);
              return;
        }

        byte[]? expectedDigest = null;
        byte flags = 0;
        if (isSbz2)
        {
            // SBZ2: read the rest of the fixed header and take the embedded digest.
            Span<byte> rest = stackalloc byte[Sbz2HeaderLen - 5];
            var got = ReadHeader(input, rest);
            if (got < rest.Length)
            {
                throw new InvalidDataException("module: truncated SBZ2 header");
            }
            if (head[4] != 0 && head[4] != 1)
            {
                throw new InvalidDataException($"module: unsupported SBZ2 codec {head[4]} (0=zstd, 1=brotli are readable)");
            }
            flags = rest[0];
            if ((flags & ~1) != 0 || rest[1] != 0 || rest[2] != 0)
            {
                throw new InvalidDataException($"module: unsupported SBZ2 flags/reserved bits ({flags})");
            }
            if ((flags & 1) != 0)
            {
                throw new InvalidDataException("module: SBZ2 keyed publisher MAC is not verifiable in this build");
            }
            expectedDigest = rest.Slice(Sbz2DigestOffset - 5, Sbz2DigestLen).ToArray();
        }
        else if (head[4] != 0 && head[4] != 1)
        {
            throw new InvalidDataException($"module: unsupported SBZ1 codec {head[4]} (0=zstd, 1=brotli are readable)");
        }
        using var decoded = head[4] == 0
              ? (Stream)new DecompressionStream(input, leaveOpen: true)
            : new BrotliStream(input, CompressionMode.Decompress, leaveOpen: true);
        if (expectedDigest is null)
        {
            CopyPooled(decoded, output, MaxUnpacked);
            return;
        }
        CopyPooledVerified(decoded, output, MaxUnpacked, expectedDigest);
    }

    /// <summary>
    /// Copy like CopyPooled, but hash every decompressed byte with BLAKE3 and compare
    /// against the SBZ2-embedded digest at the end. A mismatch throws before the
    /// caller can treat the output as valid — in the cache pipeline the temp file
    /// is then never moved into place.
    /// </summary>
    private static void CopyPooledVerified(Stream input, Stream output, long limit, byte[] expectedDigest)
    {
        var chunk = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var hasher = Blake3Hasher.Create();
        try
        {
            long total = 0;
            int n;
            while ((n = input.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += n;
                if (total > limit)
                {
                    throw new InvalidDataException($"module: decompressed size over {limit >> 20} MiB");
                }
                hasher.Update(chunk.AsSpan(0, n));
                output.Write(chunk, 0, n);
            }
            if (total == 0)
            {
                throw new InvalidDataException("module: empty decompressed payload");
            }
            var actual = new byte[32];
            hasher.Finalize(actual);
            if (!actual.AsSpan().SequenceEqual(expectedDigest))
            {
                throw new InvalidDataException("module: SBZ2 BLAKE3 digest mismatch — payload corrupt or tampered");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private static int ReadHeader(Stream input, Span<byte> head)
    {
        var total = 0;
        while (total < head.Length)
        {
            var n = input.Read(head[total..]);
            if (n == 0)
            {
                break;
            }
            total += n;
        }
        return total;
    }

    private static void CopyPooled(Stream input, Stream output, long limit)
    {
        var chunk = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long total = 0;
            int n;
            while ((n = input.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += n;
                if (total > limit)
                {
                    throw new InvalidDataException($"module: decompressed size over {limit >> 20} MiB");
                }
                output.Write(chunk, 0, n);
            }
            if (total == 0 && limit != long.MaxValue)
            {
                throw new InvalidDataException("module: empty decompressed payload");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }
}
