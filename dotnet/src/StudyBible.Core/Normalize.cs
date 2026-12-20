using System;
using System.Text;

namespace StudyBible.Core;

/// <summary>Text normalization for search (ADR 0006).</summary>
public static class Normalize
{
    private const char YoGuard = '\uE001';

    /// <summary>
    /// «Exact form» level: case, <c>ё</c>=<c>е</c>, accents and soft hyphens,
    /// pre-reform <c>ѣ</c> <c>і</c> <c>ѳ</c> <c>ѵ</c>, vowel points and te'amim (via NFD).
    /// Stemming and dictionary normalizations are separate levels, absent here.
    /// </summary>
    public static string ForSearch(string s)
    {
        SearchNormalizationRuntime.RequireActive();
        if (IsAscii(s))
        {
            // ASCII never decomposes, is never a combining mark and hits none of the
            // special cases below: only «A»–«Z» → lowercase is left (the scan-path win).
            return AsciiLower(s);
        }
        // «й» decomposes into «и»+breve, but for search «мой» and «мои» are different
        // forms: hide «й» behind a private-use char before NFD and restore it after.
        var hidden = s.AsSpan().IndexOfAny('й', 'Й') < 0
            ? s
            : s.Replace('й', YoGuard).Replace('Й', YoGuard);
        var nfd = hidden.Normalize(NormalizationForm.FormD);
        // U+0130 is the only char that grows (→ «i»+dot), so only then is headroom needed.
        var buf = new char[nfd.Length + (nfd.IndexOf('\u0130') >= 0 ? nfd.Length : 0)];
        var n = 0;
        for (var i = 0; i < nfd.Length; i++)
        {
            var c = nfd[i];
            switch (c)
            {
                case '\u00AD':
                    break;
                case YoGuard:
                    buf[n++] = 'й';
                    break;
                case 'ё':
                case 'Ё':
                case 'ѣ':
                case 'Ѣ':
                    buf[n++] = 'е';
                    break;
                case 'і':
                case 'І':
                case 'ѵ':
                case 'Ѵ':
                    buf[n++] = 'и';
                    break;
                case 'ѳ':
                case 'Ѳ':
                    buf[n++] = 'ф';
                    break;
                // Hebrew final forms → plain letters.
                case 'ך':
                    buf[n++] = 'כ';
                    break;
                case 'ם':
                    buf[n++] = 'מ';
                    break;
                case 'ן':
                    buf[n++] = 'נ';
                    break;
                case 'ף':
                    buf[n++] = 'פ';
                    break;
                case 'ץ':
                    buf[n++] = 'צ';
                    break;
                // Maqaf is the Hebrew hyphen; for search it is a word separator.
                case '\u05BE':
                    buf[n++] = ' ';
                    break;
                // Final sigma → plain (Σ already gives σ via lowercase).
                case 'ς':
                case 'Ϲ':
                    buf[n++] = 'σ';
                    break;
                // U+0130 LATIN CAPITAL LETTER I WITH DOT ABOVE: the only unconditional
                // multi-char lowercase mapping in Unicode (i + U+0307). .NET invariant
                // casing leaves it unchanged (probed), Rust char::to_lowercase expands it —
                // mirror Rust (review finding M1/M2-2). The combining dot lands in the output
                // unfiltered exactly as in the Rust original.
                case '\u0130':
                    buf[n++] = 'i';
                    buf[n++] = '\u0307';
                    break;
                default:
                    if (!IsCombining(c))
                    {
                        buf[n++] = char.ToLowerInvariant(c);
                    }
                    break;
            }
        }
        return new string(buf, 0, n);
    }

    private static bool IsAscii(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] >= 0x80)
            {
                return false;
            }
        }
        return true;
    }

    private static string AsciiLower(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] is >= 'A' and <= 'Z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (var k = 0; k < src.Length; k++)
                    {
                        var c = src[k];
                        span[k] = c is >= 'A' and <= 'Z' ? (char)(c | 0x20) : c;
                    }
                });
            }
        }
        return s;
    }

    /// <summary>Diacritics and cantillation marks (Unicode category Mn by ranges).</summary>
    internal static bool IsCombining(char c) =>
        c is >= '\u0300' and <= '\u036F' or >= '\u0483' and <= '\u0489'
            or >= '\u0591' and <= '\u05BD' or '\u05BF'
            or >= '\u05C1' and <= '\u05C2' or >= '\u05C4' and <= '\u05C5' or '\u05C7'
            or >= '\u0610' and <= '\u061A' or >= '\u064B' and <= '\u065F' or '\u0670'
            or >= '\u1AB0' and <= '\u1AFF' or >= '\u1DC0' and <= '\u1DFF'
            or >= '\u20D0' and <= '\u20FF' or >= '\uFE20' and <= '\uFE2F';
}
