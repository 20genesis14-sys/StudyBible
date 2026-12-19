using System;
using System.Buffers;
using System.IO;
using System.IO.Compression;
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

    /// <summary>True when the stream starts with the SBZ1 magic (reads and restores position).</summary>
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
        return read == 5 && magic[0] == (byte)'S' && magic[1] == (byte)'B' && magic[2] == (byte)'Z' && magic[3] == (byte)'1';
    }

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
        bool isSbz = head[0] == (byte)'S' && head[1] == (byte)'B' && head[2] == (byte)'Z' && head[3] == (byte)'1';
        if (!isSbz)
        {
            // Plain .sb: pass the already-read prefix through, then the rest. This
            // works for non-seekable streams too.
            output.Write(head[..read]);
            CopyPooled(input, output, long.MaxValue);
              return;
        }
        if (head[4] != 0 && head[4] != 1)
        {
            throw new InvalidDataException($"module: unsupported SBZ1 codec {head[4]} (0=zstd, 1=brotli are readable)");
        }
        using var decoded = head[4] == 0
              ? (Stream)new DecompressionStream(input, leaveOpen: true)
            : new BrotliStream(input, CompressionMode.Decompress, leaveOpen: true);
        CopyPooled(decoded, output, MaxUnpacked);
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
