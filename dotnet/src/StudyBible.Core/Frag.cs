using System;
using System.Collections.Generic;
using System.Text;

namespace StudyBible.Core;

/// <summary>A half-open range [Start, End) in UTF-16 code units of a <see cref="string"/>.</summary>
public readonly record struct Utf16Range(int Start, int End);

/// <summary>A half-open range [Start, End) in UTF-8 bytes of the encoded text
/// (the unit of <c>span_pack</c> in .sb modules).</summary>
public readonly record struct Utf8Range(int Start, int End);

/// <summary>
/// UTF-8 ↔ UTF-16 index conversion at the data boundary (arch doc §5.1).
/// All slicing in byte offsets happens on the UTF-8 side before decoding;
/// once decoded to <see cref="string"/>, only UTF-16 ranges are valid.
/// </summary>
public static class TextEncodingBridge
{
    /// <summary>UTF-8 byte offset of the start of UTF-16 code unit <paramref name="utf16Index"/>.</summary>
    public static int Utf16ToUtf8Index(string text, int utf16Index) =>
        Encoding.UTF8.GetByteCount(text.AsSpan(0, utf16Index));

    /// <summary>Number of UTF-16 code units in the UTF-8 byte prefix of length <paramref name="utf8ByteCount"/>.</summary>
    public static int Utf8ToUtf16Index(string text, int utf8ByteCount)
    {
        // Walk the string accumulating UTF-8 bytes; O(n) but only at the data boundary.
        var bytes = 0;
        var i = 0;
        while (i < text.Length && bytes < utf8ByteCount)
        {
            bytes += text[i] < '\u0080' ? 1 : text[i] < '\u0800' ? 2 : char.IsSurrogate(text[i]) ? 2 : 3;
            // Surrogate pair: 4 bytes total for the pair.
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                bytes += 2; // complete the pair: 2+2 = 4 bytes
                i += 2;
            }
            else
            {
                i++;
            }
        }
        return i;
    }

    public static Utf8Range ToUtf8(string text, Utf16Range range) =>
        new(Utf16ToUtf8Index(text, range.Start), Utf16ToUtf8Index(text, range.End));

    public static Utf16Range ToUtf16(string text, Utf8Range range) =>
        new(Utf8ToUtf16Index(text, range.Start), Utf8ToUtf16Index(text, range.End));
}

/// <summary>
/// Content-based text selector of a verse fragment (userdata schema 4):
/// <c>{exact, pre, post}</c> survives module updates and render-engine changes.
/// Matching runs over normalized text (letters/digits + collapsed spaces).
/// Port of frag.rs — with explicit UTF-8/UTF-16 range typing instead of raw byte tuples.
/// </summary>
public static class Frag
{
    /// <summary>Normalization for matching: letters, digits and whitespace (collapsed to
    /// single spaces) survive; punctuation, footnote marks <c>°</c> and caller letters are
    /// dropped. Returns normalized chars and a map normalized index → (start, length) in
    /// UTF-16 code units of the source string.</summary>
    // chars are Unicode scalar values (int), not UTF-16 units: astral letters must not
    // collide by shared high surrogate — mirrors Rust char iteration (review finding M1/M2-1).
    private static (List<int> Chars, List<(int Start, int Len)> Map) Normalized(string s)
    {
        var chars = new List<int>();
        var map = new List<(int, int)>();
        var prevWs = true; // no leading space
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c))
            {
                if (prevWs)
                {
                    continue;
                }
                chars.Add(' ');
                map.Add((i, 1));
                prevWs = true;

            }
            else if (char.IsLetterOrDigit(s, i))
            {
                // Surrogate pairs (astral letters) count as one alphanumeric char,
                // mirroring Rust char iteration over Unicode scalar values.
                var len = char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
                chars.Add(len == 2 ? char.ConvertToUtf32(s, i) : c);
                map.Add((i, len));
                if (len == 2)
                {
                    i++;
                }
                prevWs = false;
            }
            // Punctuation/service marks are skipped; whitespace state untouched
            // (words do not glue by themselves).
        }
        if (chars.Count > 0 && chars[^1] == ' ')
        {
            chars.RemoveAt(chars.Count - 1);
            map.RemoveAt(map.Count - 1);
        }
        return (chars, map);
    }

    /// <summary>
    /// All occurrences of the selector in <paramref name="text"/> as UTF-16 ranges:
    /// <paramref name="exact"/> — the verbatim fragment, <paramref name="pre"/>/<paramref name="post"/>
    /// — context before and after (normalized the same way; empty contexts are not checked).
    /// Ambiguity resolves by context; if it does not help, all occurrences are returned.
    /// </summary>
    public static List<Utf16Range> Find(string text, string exact, string pre, string post)
    {
        var (tchars, tmap) = Normalized(text);
        var (echars, _) = Normalized(exact);
        var (pchars, _) = Normalized(pre);
        var (qchars, _) = Normalized(post);
        var n = echars.Count;
        var result = new List<Utf16Range>();
        if (n == 0 || tchars.Count < n)
        {
            return result;
        }

        bool StartsWith(int at)
        {
            for (var i = 0; i < n; i++)
            {
                if (tchars[at + i] != echars[i])
                {
                    return false;
                }
            }
            return true;
        }

        bool PreOk(int at)
        {
            if (pchars.Count == 0)
            {
                return true;
            }
            // Context is compared flush against the fragment — no separating spaces.
            var e = at;
            while (e > 0 && tchars[e - 1] == ' ')
            {
                e--;
            }
            if (e < pchars.Count)
            {
                return false;
            }
            for (var i = 0; i < pchars.Count; i++)
            {
                if (tchars[e - pchars.Count + i] != pchars[i])
                {
                    return false;
                }
            }
            return true;
        }

        bool PostOk(int at)
        {
            if (qchars.Count == 0)
            {
                return true;
            }
            var s = at + n;
            while (s < tchars.Count && tchars[s] == ' ')
            {
                s++;
            }
            if (tchars.Count - s < qchars.Count)
            {
                return false;
            }
            for (var i = 0; i < qchars.Count; i++)
            {
                if (tchars[s + i] != qchars[i])
                {
                    return false;
                }
            }
            return true;
        }

        for (var at = 0; at <= tchars.Count - n; at++)
        {
            if (StartsWith(at) && PreOk(at) && PostOk(at))
            {
                var lo = tmap[at].Start;
                var hi = tmap[at + n - 1].Start + tmap[at + n - 1].Len;
                result.Add(new Utf16Range(lo, hi));
            }
        }
        return result;
    }

    /// <summary>
    /// All occurrences in UTF-8 bytes: decodes the input first (UTF-8 slicing is
    /// only valid on the byte side, arch doc §5.1), then converts the ranges.
    /// </summary>
    public static List<Utf8Range> FindUtf8(byte[] utf8Text, string exact, string pre, string post)
    {
        var text = Encoding.UTF8.GetString(utf8Text);
        var ranges = Find(text, exact, pre, post);
        var result = new List<Utf8Range>(ranges.Count);
        foreach (var r in ranges)
        {
            result.Add(TextEncodingBridge.ToUtf8(text, r));
        }
        return result;
    }
}
