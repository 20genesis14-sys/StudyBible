using System;
using System.Buffers;
using System.IO;
using StudyBible.Core;
using ZstdSharp;

namespace StudyBible.Data;

/// <summary>
/// SBZ1/plain-.sb → SBZ2 repack tool (ADR 0048). Existing modules are repacked,
/// never rebuilt from sources: the uncompressed SQLite image is streamed out of
/// the old container, hashed with BLAKE3 in the same pass, then recompressed
/// under the SBZ2 fixed header that carries the digest.
///
/// Disk-based two-pass pipeline, constant memory:
///   pass 1 — unpack input to a temp file while hashing every byte;
///   pass 2 — write the 40-byte SBZ2 header, then zstd-compress the temp file.
/// </summary>
public static class SbzRepack
{
    /// <summary>Repack <paramref name="inputPath"/> (.sbz SBZ1/SBZ2 or plain .sb) into SBZ2 at <paramref name="outputPath"/>.</summary>
    public static void RepackFile(string inputPath, string outputPath)
    {
        var tmp = outputPath + ".repacktmp." + Environment.ProcessId;
        try
        {
            // pass 1: unpack + hash
            byte[] digest;
            using (var input = File.OpenRead(inputPath))
            using (var tmpOut = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
            {
                digest = UnpackAndHash(input, tmpOut);
            }

            // pass 2: header + compress
            using (var raw = new FileStream(tmp, FileMode.Open, FileAccess.Read, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
            using (var output = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
            {
                WriteHeader(output, codec: 0, flags: 0, digest);
                using (var zstd = new CompressionStream(output, 19, leaveOpen: true))
                {
                    raw.CopyTo(zstd, 64 * 1024);
                }
                output.Flush(flushToDisk: true);
            }
        }
        finally
        {
            if (File.Exists(tmp))
            {
                File.Delete(tmp);
            }
        }
    }

    /// <summary>Stream-unpack any supported input into output, hashing every written byte. Returns the 32-byte BLAKE3 digest.</summary>
    private static byte[] UnpackAndHash(Stream input, Stream output)
    {
        // Unpack through a hashing write filter so every format (SBZ1, SBZ2, plain .sb)
        // is digested exactly as it lands on disk.
        var hasher = Blake3Hasher.Create();
        using var counting = new HashingWriteStream(output, hasher);
        Sbz.Unpack(input, counting);
        counting.Flush();
        var digest = new byte[32];
        hasher.Finalize(digest);
        return digest;
    }

    private static void WriteHeader(Stream output, byte codec, byte flags, byte[] digest)
    {
        Span<byte> header = stackalloc byte[Sbz.Sbz2HeaderLen];
        header[0] = (byte)'S'; header[1] = (byte)'B'; header[2] = (byte)'Z'; header[3] = (byte)'2';
        header[4] = codec;
        header[5] = flags;
        // 6-7 reserved zero; digest at 8..39
        digest.CopyTo(header.Slice(Sbz.Sbz2DigestOffset, Sbz.Sbz2DigestLen));
        output.Write(header);
    }

    private sealed class HashingWriteStream : Stream
    {
        private readonly Stream _inner;
        private readonly Blake3Hasher _hasher;

        public HashingWriteStream(Stream inner, Blake3Hasher hasher)
        {
            _inner = inner;
            _hasher = hasher;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _hasher.Update(buffer.AsSpan(offset, count));
            _inner.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            _hasher.Update(buffer);
            _inner.Write(buffer);
        }

        public override bool CanWrite => true;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
