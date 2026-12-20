using System;
using System.IO;

namespace StudyBible.Data;

/// <summary>
/// Pure managed SHA-256 (FIPS 180-4). The framework SHA256.Create resolves to
/// OpenSSL in NativeAOT Linux/Android builds and crashes there ("Cannot get
/// required symbol a2d_ASN1_OBJECT"); the digest only names a regenerable cache
/// entry, so a managed implementation carries no dependency.
/// </summary>
public sealed class Sha256Managed
{
    private static readonly uint[] K =
    {
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
        0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
        0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
        0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    };

    private readonly uint[] _state = new uint[8];
    private readonly byte[] _block = new byte[64];
    private int _blockLen;
    private ulong _totalLen;

    public Sha256Managed()
    {
        Reset();
    }

    private void Reset()
    {
        _state[0] = 0x6a09e667; _state[1] = 0xbb67ae85; _state[2] = 0x3c6ef372; _state[3] = 0xa54ff53a;
        _state[4] = 0x510e527f; _state[5] = 0x9b05688c; _state[6] = 0x1f83d9ab; _state[7] = 0x5be0cd19;
        _blockLen = 0;
        _totalLen = 0;
    }

    public void Update(ReadOnlySpan<byte> data)
    {
        _totalLen += (ulong)data.Length;
        while (data.Length > 0)
        {
            var take = Math.Min(data.Length, 64 - _blockLen);
            data[..take].CopyTo(_block.AsSpan(_blockLen));
            _blockLen += take;
            data = data[take..];
            if (_blockLen == 64)
            {
                Compress(_block);
                _blockLen = 0;
            }
        }
    }

    /// <summary>Digest of everything written so far; the instance must not be reused.</summary>
    public byte[] FinalizeDigest()
    {
        var bitLen = _totalLen * 8;
        Span<byte> pad = stackalloc byte[72];
        pad[0] = 0x80;
        var padLen = _blockLen < 56 ? 56 - _blockLen : 120 - _blockLen;
        for (var i = 0; i < 8; i++)
        {
            pad[padLen + i] = (byte)(bitLen >> (56 - 8 * i));
        }
        // Feed padding without counting it into the length.
        var saved = _totalLen;
        Update(pad[..(padLen + 8)]);
        _totalLen = saved;
        var digest = new byte[32];
        for (var i = 0; i < 8; i++)
        {
            digest[4 * i] = (byte)(_state[i] >> 24);
            digest[4 * i + 1] = (byte)(_state[i] >> 16);
            digest[4 * i + 2] = (byte)(_state[i] >> 8);
            digest[4 * i + 3] = (byte)_state[i];
        }
        return digest;
    }

    /// <summary>Streamed hash of a stream in 64 KiB blocks; the stream is not disposed.</summary>
    public static byte[] ComputeHash(Stream stream)
    {
        var hasher = new Sha256Managed();
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hasher.Update(buffer.AsSpan(0, n));
        }
        return hasher.FinalizeDigest();
    }

    private void Compress(ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[64];
        for (var i = 0; i < 16; i++)
        {
            w[i] = ((uint)block[4 * i] << 24) | ((uint)block[4 * i + 1] << 16) | ((uint)block[4 * i + 2] << 8) | block[4 * i + 3];
        }
        for (var i = 16; i < 64; i++)
        {
            var s0 = Rotr(w[i - 15], 7) ^ Rotr(w[i - 15], 18) ^ (w[i - 15] >> 3);
            var s1 = Rotr(w[i - 2], 17) ^ Rotr(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        var a = _state[0]; var b = _state[1]; var c = _state[2]; var d = _state[3];
        var e = _state[4]; var f = _state[5]; var g = _state[6]; var h = _state[7];
        for (var i = 0; i < 64; i++)
        {
            var s1 = Rotr(e, 6) ^ Rotr(e, 11) ^ Rotr(e, 25);
            var ch = (e & f) ^ (~e & g);
            var t1 = h + s1 + ch + K[i] + w[i];
            var s0 = Rotr(a, 2) ^ Rotr(a, 13) ^ Rotr(a, 22);
            var maj = (a & b) ^ (a & c) ^ (b & c);
            var t2 = s0 + maj;
            h = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
        }
        _state[0] += a; _state[1] += b; _state[2] += c; _state[3] += d;
        _state[4] += e; _state[5] += f; _state[6] += g; _state[7] += h;
    }

    private static uint Rotr(uint x, int n) => (x >> n) | (x << (32 - n));
}
