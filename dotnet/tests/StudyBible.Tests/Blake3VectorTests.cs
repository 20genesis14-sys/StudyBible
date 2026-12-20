using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Official BLAKE3 oracle: test_vectors.json from github.com/BLAKE3-team/BLAKE3,
/// commit 3d2992d47ca48a023da9f20dd458d1dadc3ab895,
/// file sha256 dcb91ea8accc77e6d6e632af7cdc1a99a9f3ae78cf648da595c7d064db32f624.
/// </summary>
public class Blake3VectorTests
{
    private static byte[] PatternInput(int len)
    {
        var data = new byte[len];
        for (int i = 0; i < len; i++) data[i] = (byte)(i % 251);
        return data;
    }

    private static byte[] FromHex(string hex)
    {
        var b = new byte[hex.Length / 2];
        for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return b;
    }

    private static string ToHex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    private static JsonElement LoadVectors()
    {
        var asm = typeof(Blake3VectorTests).Assembly;
        using var s = asm.GetManifestResourceStream("StudyBible.Tests.blake3_test_vectors.json")!;
        return JsonDocument.Parse(s).RootElement;
    }

    [Fact]
    public void AllOfficialVectors_HashKeyedDeriveKey_Pass()
    {
        var root = LoadVectors();
        string key = root.GetProperty("key").GetString()!;
        string context = root.GetProperty("context_string").GetString()!;
        var keyBytes = Encoding.ASCII.GetBytes(key);
        int cases = 0;

        foreach (var c in root.GetProperty("cases").EnumerateArray())
        {
            int len = c.GetProperty("input_len").GetInt32();
            var input = PatternInput(len);

            // hash mode, full 1024-byte XOF output must match prefix-wise: vectors give 131 bytes
            var expectedHash = c.GetProperty("hash").GetString()!;
            var h = Blake3Hasher.Create();
            h.Update(input);
            var xof = new byte[expectedHash.Length / 2];
            h.Finalize(xof);
            Assert.Equal(expectedHash, ToHex(xof));

            // keyed mode
            var expectedKeyed = c.GetProperty("keyed_hash").GetString()!;
            var hk = Blake3Hasher.CreateKeyed(keyBytes);
            hk.Update(input);
            var xofk = new byte[expectedKeyed.Length / 2];
            hk.Finalize(xofk);
            Assert.Equal(expectedKeyed, ToHex(xofk));

            // derive_key mode
            var expectedDerive = c.GetProperty("derive_key").GetString()!;
            var hd = Blake3Hasher.CreateDeriveKey(context);
            hd.Update(input);
            var xofd = new byte[expectedDerive.Length / 2];
            hd.Finalize(xofd);
            Assert.Equal(expectedDerive, ToHex(xofd));

            cases++;
        }

        Assert.True(cases >= 20, $"expected at least 20 vector cases, got {cases}");
    }

    [Fact]
    public void Streaming_MatchesOneShot_AcrossChunkBoundaries()
    {
        var input = PatternInput(10240);
        var oneShot = Blake3Hasher.Hash(input);

        foreach (int step in new[] { 1, 63, 64, 65, 1023, 1024, 1025 })
        {
            var h = Blake3Hasher.Create();
            for (int off = 0; off < input.Length; off += step)
                h.Update(input.AsSpan(off, Math.Min(step, input.Length - off)));
            var outb = new byte[32];
            h.Finalize(outb);
            Assert.Equal(oneShot, outb);
        }
    }

    [Fact]
    public void EmptyInput_HashMode_MatchesVectorCase0()
    {
        // len 0, hash starts with af1349b9... well-known BLAKE3 of empty input
        var digest = Blake3Hasher.Hash(ReadOnlySpan<byte>.Empty);
        Assert.Equal("af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262", ToHex(digest));
    }

    [Fact]
    public void KeyedMode_RejectsWrongKeyLength()
    {
        Assert.Throws<ArgumentException>(() => Blake3Hasher.CreateKeyed(new byte[16]));
        Assert.Throws<ArgumentException>(() => Blake3Hasher.CreateKeyed(new byte[64]));
    }

    [Fact]
    public void Finalize_RejectsZeroLengthOutput()
    {
        var h = Blake3Hasher.Create();
        Assert.Throws<ArgumentException>(() => h.Finalize(Span<byte>.Empty));
    }

    [Fact]
    public void DeriveKey_RejectsNullContext()
    {
        Assert.Throws<ArgumentNullException>(() => Blake3Hasher.CreateDeriveKey(null!));
    }
}
