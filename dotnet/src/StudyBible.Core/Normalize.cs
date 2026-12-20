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
        // «й» decomposes into «и»+breve, but for search «мой» and «мои» are different
        // forms: hide «й» behind a private-use char before NFD and restore it after.
        var hidden = s.Replace('й', YoGuard).Replace('Й', YoGuard);
        var nfd = hidden.Normalize(NormalizationForm.FormD);
        var outSb = new StringBuilder(nfd.Length);
        foreach (var c in nfd)
        {
            switch (c)
            {
                case '\u00AD':
                    break;
                case YoGuard:
                    outSb.Append('й');
                    break;
                case 'ё':
                case 'Ё':
                case 'ѣ':
                case 'Ѣ':
                    outSb.Append('е');
                    break;
                case 'і':
                case 'І':
                case 'ѵ':
                case 'Ѵ':
                    outSb.Append('и');
                    break;
                case 'ѳ':
                case 'Ѳ':
                    outSb.Append('ф');
                    break;
                // Hebrew final forms → plain letters.
                case 'ך':
                    outSb.Append('כ');
                    break;
                case 'ם':
                    outSb.Append('מ');
                    break;
                case 'ן':
                    outSb.Append('נ');
                    break;
                case 'ף':
                    outSb.Append('פ');
                    break;
                case 'ץ':
                    outSb.Append('צ');
                    break;
                // Maqaf is the Hebrew hyphen; for search it is a word separator.
                case '\u05BE':
                    outSb.Append(' ');
                    break;
                // Final sigma → plain (Σ already gives σ via lowercase).
                case 'ς':
                case 'Ϲ':
                    outSb.Append('σ');
                    break;
                // U+0130 LATIN CAPITAL LETTER I WITH DOT ABOVE: the only unconditional
                // multi-char lowercase mapping in Unicode (i + U+0307). .NET invariant
                // casing leaves it unchanged (probed), Rust char::to_lowercase expands it —
                // mirror Rust (review finding M1/M2-2). The combining dot lands in the output
                // unfiltered exactly as in the Rust original.
                case '\u0130':
                    outSb.Append("i\u0307");
                    break;
                default:
                    if (!IsCombining(c))
                    {
                        outSb.Append(c.ToString().ToLowerInvariant());
                    }
                    break;
            }
        }
        return outSb.ToString();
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
