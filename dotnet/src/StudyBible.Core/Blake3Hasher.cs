using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Numerics;

namespace StudyBible.Core;

/// <summary>
/// Pure managed implementation of BLAKE3 (https://github.com/BLAKE3-team/BLAKE3-specs).
/// Supports hash mode, keyed hash mode, derive_key mode, incremental streaming
/// and XOF-style arbitrary-length output. Zero native dependencies, NativeAOT-safe.
/// Hot path is allocation-free: the message schedule for all 7 rounds is precomputed
/// so no message copying or permutation buffers are needed inside compress.
/// </summary>
public sealed class Blake3Hasher
{
    private const int ChunkLen = 1024;
    private const int BlockLen = 64;

    private const uint ChunkStart = 1;
    private const uint ChunkEnd = 2;
    private const uint Parent = 4;
    private const uint Root = 8;
    private const uint FlagKeyedHash = 16;
    private const uint FlagDeriveKeyContext = 32;
    private const uint FlagDeriveKeyMaterial = 64;

    private static readonly uint[] IV =
    {
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A,
        0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
    };

    private readonly uint[] _cv = new uint[8];
    private readonly byte[] _blockBuf = new byte[BlockLen];
    private int _blockLenBytes;
    private int _blocksCompressed;
    private ulong _chunkCounter;
    private readonly uint[] _cvStack = new uint[54 * 8];
    private int _cvStackLen;
    private readonly uint _flags;
    private readonly uint[] _keyWords = new uint[8];

    private Blake3Hasher(uint[] keyWords, uint flags)
    {
        Array.Copy(keyWords, _keyWords, 8);
        Array.Copy(keyWords, _cv, 8);
        _flags = flags;
    }

    /// <summary>Create a plain hash-mode hasher.</summary>
    public static Blake3Hasher Create() => new(IV, 0);

    /// <summary>Create a keyed hash-mode hasher. Key must be exactly 32 bytes.</summary>
    public static Blake3Hasher CreateKeyed(ReadOnlySpan<byte> key)
    {
        if (key.Length != 32)
            throw new ArgumentException("BLAKE3 keyed mode requires a 32-byte key.", nameof(key));
        var kw = new uint[8];
        for (int i = 0; i < 8; i++)
            kw[i] = BinaryPrimitives.ReadUInt32LittleEndian(key.Slice(i * 4, 4));
        return new Blake3Hasher(kw, FlagKeyedHash);
    }

    /// <summary>Create a derive_key-mode hasher for the given context string.</summary>
    public static Blake3Hasher CreateDeriveKey(string context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        var ctxHasher = new Blake3Hasher(IV, FlagDeriveKeyContext);
        ctxHasher.Update(System.Text.Encoding.UTF8.GetBytes(context));
        var contextKey = new byte[32];
        ctxHasher.Finalize(contextKey);
        var kw = new uint[8];
        for (int i = 0; i < 8; i++)
            kw[i] = BinaryPrimitives.ReadUInt32LittleEndian(contextKey.AsSpan(i * 4, 4));
        return new Blake3Hasher(kw, FlagDeriveKeyMaterial);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint RotR(uint x, int n) => BitOperations.RotateRight(x, n);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void G(Span<uint> s, int a, int b, int c, int d, uint mx, uint my)
    {
        s[a] = s[a] + s[b] + mx;
        s[d] = RotR(s[d] ^ s[a], 16);
        s[c] += s[d];
        s[b] = RotR(s[b] ^ s[c], 12);
        s[a] = s[a] + s[b] + my;
        s[d] = RotR(s[d] ^ s[a], 8);
        s[c] += s[d];
        s[b] = RotR(s[b] ^ s[c], 7);
    }

    /// <summary>Fully unrolled allocation-free compress. Writes 16 output words into out16.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Compress(ReadOnlySpan<uint> cv, ReadOnlySpan<uint> blockWords, ulong counter, uint blockLen, uint flags, Span<uint> out16)
    {
        uint s0 = cv[0], s1 = cv[1], s2 = cv[2], s3 = cv[3], s4 = cv[4], s5 = cv[5], s6 = cv[6], s7 = cv[7];
        uint s8 = IV[0], s9 = IV[1], s10 = IV[2], s11 = IV[3];
        uint s12 = (uint)counter, s13 = (uint)(counter >> 32), s14 = blockLen, s15 = flags;
        uint m0 = blockWords[0], m1 = blockWords[1], m2 = blockWords[2], m3 = blockWords[3];
        uint m4 = blockWords[4], m5 = blockWords[5], m6 = blockWords[6], m7 = blockWords[7];
        uint m8 = blockWords[8], m9 = blockWords[9], m10 = blockWords[10], m11 = blockWords[11];
        uint m12 = blockWords[12], m13 = blockWords[13], m14 = blockWords[14], m15 = blockWords[15];

        // round 0
      s0 = s0 + s4 + m0; s12 = RotR(s12 ^ s0, 16);
      s8 += s12; s4 = RotR(s4 ^ s8, 12);
      s0 = s0 + s4 + m1; s12 = RotR(s12 ^ s0, 8);
      s8 += s12; s4 = RotR(s4 ^ s8, 7);
      s1 = s1 + s5 + m2; s13 = RotR(s13 ^ s1, 16);
      s9 += s13; s5 = RotR(s5 ^ s9, 12);
      s1 = s1 + s5 + m3; s13 = RotR(s13 ^ s1, 8);
      s9 += s13; s5 = RotR(s5 ^ s9, 7);
      s2 = s2 + s6 + m4; s14 = RotR(s14 ^ s2, 16);
      s10 += s14; s6 = RotR(s6 ^ s10, 12);
      s2 = s2 + s6 + m5; s14 = RotR(s14 ^ s2, 8);
      s10 += s14; s6 = RotR(s6 ^ s10, 7);
      s3 = s3 + s7 + m6; s15 = RotR(s15 ^ s3, 16);
      s11 += s15; s7 = RotR(s7 ^ s11, 12);
      s3 = s3 + s7 + m7; s15 = RotR(s15 ^ s3, 8);
      s11 += s15; s7 = RotR(s7 ^ s11, 7);
      s0 = s0 + s5 + m8; s15 = RotR(s15 ^ s0, 16);
      s10 += s15; s5 = RotR(s5 ^ s10, 12);
      s0 = s0 + s5 + m9; s15 = RotR(s15 ^ s0, 8);
      s10 += s15; s5 = RotR(s5 ^ s10, 7);
      s1 = s1 + s6 + m10; s12 = RotR(s12 ^ s1, 16);
      s11 += s12; s6 = RotR(s6 ^ s11, 12);
      s1 = s1 + s6 + m11; s12 = RotR(s12 ^ s1, 8);
      s11 += s12; s6 = RotR(s6 ^ s11, 7);
      s2 = s2 + s7 + m12; s13 = RotR(s13 ^ s2, 16);
      s8 += s13; s7 = RotR(s7 ^ s8, 12);
      s2 = s2 + s7 + m13; s13 = RotR(s13 ^ s2, 8);
      s8 += s13; s7 = RotR(s7 ^ s8, 7);
      s3 = s3 + s4 + m14; s14 = RotR(s14 ^ s3, 16);
      s9 += s14; s4 = RotR(s4 ^ s9, 12);
      s3 = s3 + s4 + m15; s14 = RotR(s14 ^ s3, 8);
      s9 += s14; s4 = RotR(s4 ^ s9, 7);

        // round 1
      s0 = s0 + s4 + m2; s12 = RotR(s12 ^ s0, 16);
      s8 += s12; s4 = RotR(s4 ^ s8, 12);
      s0 = s0 + s4 + m6; s12 = RotR(s12 ^ s0, 8);
      s8 += s12; s4 = RotR(s4 ^ s8, 7);
      s1 = s1 + s5 + m3; s13 = RotR(s13 ^ s1, 16);
      s9 += s13; s5 = RotR(s5 ^ s9, 12);
      s1 = s1 + s5 + m10; s13 = RotR(s13 ^ s1, 8);
      s9 += s13; s5 = RotR(s5 ^ s9, 7);
      s2 = s2 + s6 + m7; s14 = RotR(s14 ^ s2, 16);
      s10 += s14; s6 = RotR(s6 ^ s10, 12);
      s2 = s2 + s6 + m0; s14 = RotR(s14 ^ s2, 8);
      s10 += s14; s6 = RotR(s6 ^ s10, 7);
      s3 = s3 + s7 + m4; s15 = RotR(s15 ^ s3, 16);
      s11 += s15; s7 = RotR(s7 ^ s11, 12);
      s3 = s3 + s7 + m13; s15 = RotR(s15 ^ s3, 8);
      s11 += s15; s7 = RotR(s7 ^ s11, 7);
      s0 = s0 + s5 + m1; s15 = RotR(s15 ^ s0, 16);
      s10 += s15; s5 = RotR(s5 ^ s10, 12);
      s0 = s0 + s5 + m11; s15 = RotR(s15 ^ s0, 8);
      s10 += s15; s5 = RotR(s5 ^ s10, 7);
      s1 = s1 + s6 + m12; s12 = RotR(s12 ^ s1, 16);
      s11 += s12; s6 = RotR(s6 ^ s11, 12);
      s1 = s1 + s6 + m5; s12 = RotR(s12 ^ s1, 8);
      s11 += s12; s6 = RotR(s6 ^ s11, 7);
      s2 = s2 + s7 + m9; s13 = RotR(s13 ^ s2, 16);
      s8 += s13; s7 = RotR(s7 ^ s8, 12);
      s2 = s2 + s7 + m14; s13 = RotR(s13 ^ s2, 8);
      s8 += s13; s7 = RotR(s7 ^ s8, 7);
      s3 = s3 + s4 + m15; s14 = RotR(s14 ^ s3, 16);
      s9 += s14; s4 = RotR(s4 ^ s9, 12);
      s3 = s3 + s4 + m8; s14 = RotR(s14 ^ s3, 8);
      s9 += s14; s4 = RotR(s4 ^ s9, 7);

        // round 2
      s0 = s0 + s4 + m3; s12 = RotR(s12 ^ s0, 16);
      s8 += s12; s4 = RotR(s4 ^ s8, 12);
      s0 = s0 + s4 + m4; s12 = RotR(s12 ^ s0, 8);
      s8 += s12; s4 = RotR(s4 ^ s8, 7);
      s1 = s1 + s5 + m10; s13 = RotR(s13 ^ s1, 16);
      s9 += s13; s5 = RotR(s5 ^ s9, 12);
      s1 = s1 + s5 + m12; s13 = RotR(s13 ^ s1, 8);
      s9 += s13; s5 = RotR(s5 ^ s9, 7);
      s2 = s2 + s6 + m13; s14 = RotR(s14 ^ s2, 16);
      s10 += s14; s6 = RotR(s6 ^ s10, 12);
      s2 = s2 + s6 + m2; s14 = RotR(s14 ^ s2, 8);
      s10 += s14; s6 = RotR(s6 ^ s10, 7);
      s3 = s3 + s7 + m7; s15 = RotR(s15 ^ s3, 16);
      s11 += s15; s7 = RotR(s7 ^ s11, 12);
      s3 = s3 + s7 + m14; s15 = RotR(s15 ^ s3, 8);
      s11 += s15; s7 = RotR(s7 ^ s11, 7);
      s0 = s0 + s5 + m6; s15 = RotR(s15 ^ s0, 16);
      s10 += s15; s5 = RotR(s5 ^ s10, 12);
      s0 = s0 + s5 + m5; s15 = RotR(s15 ^ s0, 8);
      s10 += s15; s5 = RotR(s5 ^ s10, 7);
      s1 = s1 + s6 + m9; s12 = RotR(s12 ^ s1, 16);
      s11 += s12; s6 = RotR(s6 ^ s11, 12);
      s1 = s1 + s6 + m0; s12 = RotR(s12 ^ s1, 8);
      s11 += s12; s6 = RotR(s6 ^ s11, 7);
      s2 = s2 + s7 + m11; s13 = RotR(s13 ^ s2, 16);
      s8 += s13; s7 = RotR(s7 ^ s8, 12);
      s2 = s2 + s7 + m15; s13 = RotR(s13 ^ s2, 8);
      s8 += s13; s7 = RotR(s7 ^ s8, 7);
      s3 = s3 + s4 + m8; s14 = RotR(s14 ^ s3, 16);
      s9 += s14; s4 = RotR(s4 ^ s9, 12);
      s3 = s3 + s4 + m1; s14 = RotR(s14 ^ s3, 8);
      s9 += s14; s4 = RotR(s4 ^ s9, 7);

        // round 3
      s0 = s0 + s4 + m10; s12 = RotR(s12 ^ s0, 16);
      s8 += s12; s4 = RotR(s4 ^ s8, 12);
      s0 = s0 + s4 + m7; s12 = RotR(s12 ^ s0, 8);
      s8 += s12; s4 = RotR(s4 ^ s8, 7);
      s1 = s1 + s5 + m12; s13 = RotR(s13 ^ s1, 16);
      s9 += s13; s5 = RotR(s5 ^ s9, 12);
      s1 = s1 + s5 + m9; s13 = RotR(s13 ^ s1, 8);
      s9 += s13; s5 = RotR(s5 ^ s9, 7);
      s2 = s2 + s6 + m14; s14 = RotR(s14 ^ s2, 16);
      s10 += s14; s6 = RotR(s6 ^ s10, 12);
      s2 = s2 + s6 + m3; s14 = RotR(s14 ^ s2, 8);
      s10 += s14; s6 = RotR(s6 ^ s10, 7);
      s3 = s3 + s7 + m13; s15 = RotR(s15 ^ s3, 16);
      s11 += s15; s7 = RotR(s7 ^ s11, 12);
      s3 = s3 + s7 + m15; s15 = RotR(s15 ^ s3, 8);
      s11 += s15; s7 = RotR(s7 ^ s11, 7);
      s0 = s0 + s5 + m4; s15 = RotR(s15 ^ s0, 16);
      s10 += s15; s5 = RotR(s5 ^ s10, 12);
      s0 = s0 + s5 + m0; s15 = RotR(s15 ^ s0, 8);
      s10 += s15; s5 = RotR(s5 ^ s10, 7);
      s1 = s1 + s6 + m11; s12 = RotR(s12 ^ s1, 16);
      s11 += s12; s6 = RotR(s6 ^ s11, 12);
      s1 = s1 + s6 + m2; s12 = RotR(s12 ^ s1, 8);
      s11 += s12; s6 = RotR(s6 ^ s11, 7);
      s2 = s2 + s7 + m5; s13 = RotR(s13 ^ s2, 16);
      s8 += s13; s7 = RotR(s7 ^ s8, 12);
      s2 = s2 + s7 + m8; s13 = RotR(s13 ^ s2, 8);
      s8 += s13; s7 = RotR(s7 ^ s8, 7);
      s3 = s3 + s4 + m1; s14 = RotR(s14 ^ s3, 16);
      s9 += s14; s4 = RotR(s4 ^ s9, 12);
      s3 = s3 + s4 + m6; s14 = RotR(s14 ^ s3, 8);
      s9 += s14; s4 = RotR(s4 ^ s9, 7);

        // round 4
      s0 = s0 + s4 + m12; s12 = RotR(s12 ^ s0, 16);
      s8 += s12; s4 = RotR(s4 ^ s8, 12);
      s0 = s0 + s4 + m13; s12 = RotR(s12 ^ s0, 8);
      s8 += s12; s4 = RotR(s4 ^ s8, 7);
      s1 = s1 + s5 + m9; s13 = RotR(s13 ^ s1, 16);
      s9 += s13; s5 = RotR(s5 ^ s9, 12);
      s1 = s1 + s5 + m11; s13 = RotR(s13 ^ s1, 8);
      s9 += s13; s5 = RotR(s5 ^ s9, 7);
      s2 = s2 + s6 + m15; s14 = RotR(s14 ^ s2, 16);
      s10 += s14; s6 = RotR(s6 ^ s10, 12);
      s2 = s2 + s6 + m10; s14 = RotR(s14 ^ s2, 8);
      s10 += s14; s6 = RotR(s6 ^ s10, 7);
      s3 = s3 + s7 + m14; s15 = RotR(s15 ^ s3, 16);
      s11 += s15; s7 = RotR(s7 ^ s11, 12);
      s3 = s3 + s7 + m8; s15 = RotR(s15 ^ s3, 8);
      s11 += s15; s7 = RotR(s7 ^ s11, 7);
      s0 = s0 + s5 + m7; s15 = RotR(s15 ^ s0, 16);
      s10 += s15; s5 = RotR(s5 ^ s10, 12);
      s0 = s0 + s5 + m2; s15 = RotR(s15 ^ s0, 8);
      s10 += s15; s5 = RotR(s5 ^ s10, 7);
      s1 = s1 + s6 + m5; s12 = RotR(s12 ^ s1, 16);
      s11 += s12; s6 = RotR(s6 ^ s11, 12);
      s1 = s1 + s6 + m3; s12 = RotR(s12 ^ s1, 8);
      s11 += s12; s6 = RotR(s6 ^ s11, 7);
      s2 = s2 + s7 + m0; s13 = RotR(s13 ^ s2, 16);
      s8 += s13; s7 = RotR(s7 ^ s8, 12);
      s2 = s2 + s7 + m1; s13 = RotR(s13 ^ s2, 8);
      s8 += s13; s7 = RotR(s7 ^ s8, 7);
      s3 = s3 + s4 + m6; s14 = RotR(s14 ^ s3, 16);
      s9 += s14; s4 = RotR(s4 ^ s9, 12);
      s3 = s3 + s4 + m4; s14 = RotR(s14 ^ s3, 8);
      s9 += s14; s4 = RotR(s4 ^ s9, 7);

        // round 5
      s0 = s0 + s4 + m9; s12 = RotR(s12 ^ s0, 16);
      s8 += s12; s4 = RotR(s4 ^ s8, 12);
      s0 = s0 + s4 + m14; s12 = RotR(s12 ^ s0, 8);
      s8 += s12; s4 = RotR(s4 ^ s8, 7);
      s1 = s1 + s5 + m11; s13 = RotR(s13 ^ s1, 16);
      s9 += s13; s5 = RotR(s5 ^ s9, 12);
      s1 = s1 + s5 + m5; s13 = RotR(s13 ^ s1, 8);
      s9 += s13; s5 = RotR(s5 ^ s9, 7);
      s2 = s2 + s6 + m8; s14 = RotR(s14 ^ s2, 16);
      s10 += s14; s6 = RotR(s6 ^ s10, 12);
      s2 = s2 + s6 + m12; s14 = RotR(s14 ^ s2, 8);
      s10 += s14; s6 = RotR(s6 ^ s10, 7);
      s3 = s3 + s7 + m15; s15 = RotR(s15 ^ s3, 16);
      s11 += s15; s7 = RotR(s7 ^ s11, 12);
      s3 = s3 + s7 + m1; s15 = RotR(s15 ^ s3, 8);
      s11 += s15; s7 = RotR(s7 ^ s11, 7);
      s0 = s0 + s5 + m13; s15 = RotR(s15 ^ s0, 16);
      s10 += s15; s5 = RotR(s5 ^ s10, 12);
      s0 = s0 + s5 + m3; s15 = RotR(s15 ^ s0, 8);
      s10 += s15; s5 = RotR(s5 ^ s10, 7);
      s1 = s1 + s6 + m0; s12 = RotR(s12 ^ s1, 16);
      s11 += s12; s6 = RotR(s6 ^ s11, 12);
      s1 = s1 + s6 + m10; s12 = RotR(s12 ^ s1, 8);
      s11 += s12; s6 = RotR(s6 ^ s11, 7);
      s2 = s2 + s7 + m2; s13 = RotR(s13 ^ s2, 16);
      s8 += s13; s7 = RotR(s7 ^ s8, 12);
      s2 = s2 + s7 + m6; s13 = RotR(s13 ^ s2, 8);
      s8 += s13; s7 = RotR(s7 ^ s8, 7);
      s3 = s3 + s4 + m4; s14 = RotR(s14 ^ s3, 16);
      s9 += s14; s4 = RotR(s4 ^ s9, 12);
      s3 = s3 + s4 + m7; s14 = RotR(s14 ^ s3, 8);
      s9 += s14; s4 = RotR(s4 ^ s9, 7);

        // round 6
      s0 = s0 + s4 + m11; s12 = RotR(s12 ^ s0, 16);
      s8 += s12; s4 = RotR(s4 ^ s8, 12);
      s0 = s0 + s4 + m15; s12 = RotR(s12 ^ s0, 8);
      s8 += s12; s4 = RotR(s4 ^ s8, 7);
      s1 = s1 + s5 + m5; s13 = RotR(s13 ^ s1, 16);
      s9 += s13; s5 = RotR(s5 ^ s9, 12);
      s1 = s1 + s5 + m0; s13 = RotR(s13 ^ s1, 8);
      s9 += s13; s5 = RotR(s5 ^ s9, 7);
      s2 = s2 + s6 + m1; s14 = RotR(s14 ^ s2, 16);
      s10 += s14; s6 = RotR(s6 ^ s10, 12);
      s2 = s2 + s6 + m9; s14 = RotR(s14 ^ s2, 8);
      s10 += s14; s6 = RotR(s6 ^ s10, 7);
      s3 = s3 + s7 + m8; s15 = RotR(s15 ^ s3, 16);
      s11 += s15; s7 = RotR(s7 ^ s11, 12);
      s3 = s3 + s7 + m6; s15 = RotR(s15 ^ s3, 8);
      s11 += s15; s7 = RotR(s7 ^ s11, 7);
      s0 = s0 + s5 + m14; s15 = RotR(s15 ^ s0, 16);
      s10 += s15; s5 = RotR(s5 ^ s10, 12);
      s0 = s0 + s5 + m10; s15 = RotR(s15 ^ s0, 8);
      s10 += s15; s5 = RotR(s5 ^ s10, 7);
      s1 = s1 + s6 + m2; s12 = RotR(s12 ^ s1, 16);
      s11 += s12; s6 = RotR(s6 ^ s11, 12);
      s1 = s1 + s6 + m12; s12 = RotR(s12 ^ s1, 8);
      s11 += s12; s6 = RotR(s6 ^ s11, 7);
      s2 = s2 + s7 + m3; s13 = RotR(s13 ^ s2, 16);
      s8 += s13; s7 = RotR(s7 ^ s8, 12);
      s2 = s2 + s7 + m4; s13 = RotR(s13 ^ s2, 8);
      s8 += s13; s7 = RotR(s7 ^ s8, 7);
      s3 = s3 + s4 + m7; s14 = RotR(s14 ^ s3, 16);
      s9 += s14; s4 = RotR(s4 ^ s9, 12);
      s3 = s3 + s4 + m13; s14 = RotR(s14 ^ s3, 8);
      s9 += s14; s4 = RotR(s4 ^ s9, 7);

        out16[0] = s0 ^ s8; out16[1] = s1 ^ s9; out16[2] = s2 ^ s10; out16[3] = s3 ^ s11;
        out16[4] = s4 ^ s12; out16[5] = s5 ^ s13; out16[6] = s6 ^ s14; out16[7] = s7 ^ s15;
        out16[8] = s8 ^ cv[0]; out16[9] = s9 ^ cv[1]; out16[10] = s10 ^ cv[2]; out16[11] = s11 ^ cv[3];
        out16[12] = s12 ^ cv[4]; out16[13] = s13 ^ cv[5]; out16[14] = s14 ^ cv[6]; out16[15] = s15 ^ cv[7];
    }

    private static void WordsFromBlock(ReadOnlySpan<byte> block, int blockLen, Span<uint> words)
    {
        if (blockLen == BlockLen)
        {
            for (int i = 0; i < 16; i++)
                words[i] = BinaryPrimitives.ReadUInt32LittleEndian(block.Slice(i * 4, 4));
            return;
        }
        for (int i = 0; i < 16; i++)
        {
            int bs = i * 4;
            uint w = 0;
            for (int j = 0; j < 4 && bs + j < blockLen; j++)
                w |= (uint)block[bs + j] << (8 * j);
            words[i] = w;
        }
    }

    private void CompressChunkBlock()
    {
        Span<uint> words = stackalloc uint[16];
        WordsFromBlock(_blockBuf, BlockLen, words);
        Span<uint> out16 = stackalloc uint[16];
        uint startFlag = _blocksCompressed == 0 ? ChunkStart : 0;
        Compress(_cv, words, _chunkCounter, BlockLen, _flags | startFlag, out16);
        for (int i = 0; i < 8; i++) _cv[i] = out16[i];
        _blocksCompressed++;
        _blockLenBytes = 0;
    }

    /// <summary>Feed input bytes into the hasher.</summary>
    public void Update(ReadOnlySpan<byte> input)
    {
        Span<uint> outCv = stackalloc uint[8];
        while (input.Length > 0)
        {
            if (ChunkLength() == ChunkLen)
            {
                ChunkOutputChainingValue(outCv);
                ulong totalChunks = _chunkCounter + 1;
                AddChunkChainingValue(outCv, totalChunks);
                Array.Copy(_keyWords, _cv, 8);
                _chunkCounter = totalChunks;
                _blocksCompressed = 0;
                _blockLenBytes = 0;
            }

            int want = ChunkLen - ChunkLength();
            int take = Math.Min(want, input.Length);
            UpdateChunk(input.Slice(0, take));
            input = input.Slice(take);
        }
    }

    private int ChunkLength() => _blocksCompressed * BlockLen + _blockLenBytes;

    private void UpdateChunk(ReadOnlySpan<byte> input)
    {
        Span<uint> words = stackalloc uint[16];
        Span<uint> out16 = stackalloc uint[16];
        while (input.Length > 0)
        {
            // A complete chunk stays untouched: the outer Update loop rolls it over,
            // because the final block must carry CHUNK_END in the output node.
            if (ChunkLength() >= ChunkLen)
                return;

            // Fast path: compress full blocks straight from input with no buffered copy.
            // Never compress the 16th block of a chunk or the last block of input here:
            // both must stay buffered so the correct end flags can be applied later.
            if (_blockLenBytes == 0)
            {
                if (BitConverter.IsLittleEndian)
                {
                    // zero-copy: cast input bytes to words directly
                    while (input.Length > BlockLen && ChunkLength() < ChunkLen - BlockLen)
                    {
                        var w = MemoryMarshal.Cast<byte, uint>(input);
                        uint startFlag = _blocksCompressed == 0 ? ChunkStart : 0;
                        Compress(_cv, w, _chunkCounter, BlockLen, _flags | startFlag, out16);
                        for (int i = 0; i < 8; i++) _cv[i] = out16[i];
                        _blocksCompressed++;
                        input = input.Slice(BlockLen);
                    }
                }
                else
                {
                    while (input.Length > BlockLen && ChunkLength() < ChunkLen - BlockLen)
                    {
                        WordsFromBlock(input, BlockLen, words);
                        uint startFlag2 = _blocksCompressed == 0 ? ChunkStart : 0;
                        Compress(_cv, words, _chunkCounter, BlockLen, _flags | startFlag2, out16);
                        for (int i = 0; i < 8; i++) _cv[i] = out16[i];
                        _blocksCompressed++;
                        input = input.Slice(BlockLen);
                    }
                }
                if (input.Length == 0)
                    return;
            }

            if (_blockLenBytes == BlockLen)
                CompressChunkBlock();
            if (ChunkLength() >= ChunkLen)
                return;
            int want = Math.Min(BlockLen - _blockLenBytes, ChunkLen - ChunkLength());
            int take = Math.Min(want, input.Length);
            if (take <= 0) return;
            input.Slice(0, take).CopyTo(_blockBuf.AsSpan(_blockLenBytes));
            _blockLenBytes += take;
            input = input.Slice(take);
        }
    }

    private void ChunkOutputChainingValue(Span<uint> outCv)
    {
        Span<uint> words = stackalloc uint[16];
        WordsFromBlock(_blockBuf, _blockLenBytes, words);
        Span<uint> out16 = stackalloc uint[16];
        uint startFlag = _blocksCompressed == 0 ? ChunkStart : 0;
        Compress(_cv, words, _chunkCounter, (uint)_blockLenBytes, _flags | startFlag | ChunkEnd, out16);
        for (int i = 0; i < 8; i++) outCv[i] = out16[i];
    }

    private void AddChunkChainingValue(ReadOnlySpan<uint> newCv, ulong totalChunks)
    {
        Span<uint> cur = stackalloc uint[8];
        Span<uint> parentOut = stackalloc uint[8];
        newCv.CopyTo(cur);
        while ((totalChunks & 1) == 0)
        {
            _cvStackLen--;
            ParentCv(_cvStack.AsSpan(_cvStackLen * 8, 8), cur, parentOut);
            parentOut.CopyTo(cur);
            totalChunks >>= 1;
        }
        cur.CopyTo(_cvStack.AsSpan(_cvStackLen * 8, 8));
        _cvStackLen++;
    }

    private void ParentCv(ReadOnlySpan<uint> left, ReadOnlySpan<uint> right, Span<uint> outCv)
    {
        Span<uint> bw = stackalloc uint[16];
        left.CopyTo(bw);
        right.CopyTo(bw.Slice(8));
        Span<uint> out16 = stackalloc uint[16];
        Compress(_keyWords, bw, 0, BlockLen, _flags | Parent, out16);
        for (int i = 0; i < 8; i++) outCv[i] = out16[i];
    }

    /// <summary>Write the final hash. Output length may be any positive number of bytes (XOF).</summary>
    public void Finalize(Span<byte> output)
    {
        if (output.Length == 0)
            throw new ArgumentException("Output must be at least 1 byte.", nameof(output));

        // Snapshot of the current chunk output node.
        Span<uint> cvNow = stackalloc uint[8];
        _cv.CopyTo(cvNow);
        Span<uint> bw = stackalloc uint[16];
        WordsFromBlock(_blockBuf, _blockLenBytes, bw);
        ulong counterNow = _chunkCounter;
        uint blockLenNow = (uint)_blockLenBytes;
        uint flagsNow = _flags | (_blocksCompressed == 0 ? ChunkStart : 0) | ChunkEnd;
        int parents = _cvStackLen;

        // Fold in parent nodes from the top of the cv stack down.
        Span<uint> out16t = stackalloc uint[16];
        Span<uint> newBw = stackalloc uint[16];
        while (parents > 0)
        {
            parents--;
            Compress(cvNow, bw, counterNow, blockLenNow, flagsNow, out16t);
            // child cv = first 8 words; new node is the parent block
            for (int i = 0; i < 8; i++) newBw[i] = _cvStack[parents * 8 + i];
            for (int i = 0; i < 8; i++) newBw[8 + i] = out16t[i];
            newBw.CopyTo(bw);
            _keyWords.CopyTo(cvNow);
            counterNow = 0;
            blockLenNow = BlockLen;
            flagsNow = _flags | Parent;
        }

        // XOF: root output blocks keyed by output block counter.
        Span<byte> outBuf = stackalloc byte[64];
        Span<uint> out16 = stackalloc uint[16];
        ulong outBlockCounter = 0;
        int written = 0;
        while (written < output.Length)
        {
            Compress(cvNow, bw, outBlockCounter, blockLenNow, flagsNow | Root, out16);
            for (int i = 0; i < 16; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(outBuf.Slice(i * 4, 4), out16[i]);
            int take = Math.Min(64, output.Length - written);
            outBuf.Slice(0, take).CopyTo(output.Slice(written));
            written += take;
            outBlockCounter++;
        }
    }

    /// <summary>Convenience: one-shot hash of data, 32-byte digest.</summary>
    public static byte[] Hash(ReadOnlySpan<byte> data)
    {
        var h = Create();
        h.Update(data);
        var outb = new byte[32];
        h.Finalize(outb);
        return outb;
    }

    /// <summary>Convenience: one-shot keyed hash of data, 32-byte MAC.</summary>
    public static byte[] KeyedHash(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
    {
        var h = CreateKeyed(key);
        h.Update(data);
        var outb = new byte[32];
        h.Finalize(outb);
        return outb;
    }

    /// <summary>Convenience: one-shot derive_key hash of material, 32-byte key.</summary>
    public static byte[] DeriveKey(string context, ReadOnlySpan<byte> material)
    {
        var h = CreateDeriveKey(context);
        h.Update(material);
        var outb = new byte[32];
        h.Finalize(outb);
        return outb;
    }
}
