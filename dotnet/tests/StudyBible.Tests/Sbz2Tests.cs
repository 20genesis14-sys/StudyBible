using System;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;
using ZstdSharp;

namespace StudyBible.Tests;

public class Sbz2Tests
{
    private static byte[] FakePayload(int len)
    {
        var data = new byte[len];
        unchecked
        {
            uint x = 99;
            for (int i = 0; i < len; i++)
            {
                x = x * 1664525u + 1013904223u;
                data[i] = (byte)(x >> 16);
            }
        }
        return data;
    }

    private static byte[] MakeSbz1(byte[] payload)
    {
        using var ms = new MemoryStream();
        ms.WriteByte((byte)'S'); ms.WriteByte((byte)'B'); ms.WriteByte((byte)'Z'); ms.WriteByte((byte)'1');
        ms.WriteByte(0); // zstd
        using (var zstd = new CompressionStream(ms, leaveOpen: true))
        {
            zstd.Write(payload, 0, payload.Length);
        }
        return ms.ToArray();
    }

    [Fact]
    public void Repack_Sbz1ToSbz2_RoundTripsPayload()
    {
        var payload = FakePayload(200_000);
        var sbz1 = MakeSbz1(payload);
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "sbz2test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var inPath = Path.Combine(dir, "in.sbz");
            var outPath = Path.Combine(dir, "out.sbz");
            File.WriteAllBytes(inPath, sbz1);
            SbzRepack.RepackFile(inPath, outPath);

            var sbz2 = File.ReadAllBytes(outPath);
            Assert.Equal((byte)'S', sbz2[0]);
            Assert.Equal((byte)'2', sbz2[3]);
            Assert.True(Sbz.IsSbz(new MemoryStream(sbz2)));

            // digest inside the header must equal BLAKE3 of the payload
            var expected = Blake3Hasher.Hash(payload);
            Assert.True(expected.AsSpan().SequenceEqual(sbz2.AsSpan(Sbz.Sbz2DigestOffset, Sbz.Sbz2DigestLen)));

            // full unpack round-trip
            using var unpacked = new MemoryStream();
            Sbz.Unpack(new MemoryStream(sbz2), unpacked);
            Assert.Equal(payload, unpacked.ToArray());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Unpack_Sbz2_TamperedPayload_ThrowsDigestMismatch()
    {
        var payload = FakePayload(100_000);
        var sbz1 = MakeSbz1(payload);
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "sbz2test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var inPath = Path.Combine(dir, "in.sbz");
            var outPath = Path.Combine(dir, "out.sbz");
            File.WriteAllBytes(inPath, sbz1);
            SbzRepack.RepackFile(inPath, outPath);

            var sbz2 = File.ReadAllBytes(outPath);
            // flip a byte inside the compressed payload (well past the header)
            sbz2[^5] ^= 0xFF;
            using var unpacked = new MemoryStream();
            Assert.ThrowsAny<InvalidDataException>(() => Sbz.Unpack(new MemoryStream(sbz2), unpacked));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Unpack_Sbz2_TamperedDigest_ThrowsDigestMismatch()
    {
        var payload = FakePayload(50_000);
        var sbz1 = MakeSbz1(payload);
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "sbz2test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var inPath = Path.Combine(dir, "in.sbz");
            var outPath = Path.Combine(dir, "out.sbz");
            File.WriteAllBytes(inPath, sbz1);
            SbzRepack.RepackFile(inPath, outPath);

            var sbz2 = File.ReadAllBytes(outPath);
            sbz2[Sbz.Sbz2DigestOffset] ^= 0xFF; // corrupt the embedded digest itself
            using var unpacked = new MemoryStream();
            Assert.ThrowsAny<InvalidDataException>(() => Sbz.Unpack(new MemoryStream(sbz2), unpacked));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Repack_PlainSb_PassesThroughUnchangedContent()
    {
        var payload = FakePayload(80_000);
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "sbz2test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var inPath = Path.Combine(dir, "in.sb");
            var outPath = Path.Combine(dir, "out.sbz");
            File.WriteAllBytes(inPath, payload);
            SbzRepack.RepackFile(inPath, outPath);

            var sbz2 = File.ReadAllBytes(outPath);
            using var unpacked = new MemoryStream();
            Sbz.Unpack(new MemoryStream(sbz2), unpacked);
            Assert.Equal(payload, unpacked.ToArray());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Unpack_Sbz1_StillWorks_Unverified()
    {
        var payload = FakePayload(60_000);
        var sbz1 = MakeSbz1(payload);
        using var unpacked = new MemoryStream();
        Sbz.Unpack(new MemoryStream(sbz1), unpacked);
        Assert.Equal(payload, unpacked.ToArray());
    }
}
