using System;
using System.Collections.Generic;

namespace StudyBible.Core;

/// <summary>
/// Snowball stemmers for English (Porter2) and Russian, a 1:1 port of the algorithms
/// behind rust-stemmers 1.2.0 (the generated snowball code in
/// rust-stemmers/src/snowball/algorithms/{english,russian}.rs, oracle of the Flutter
/// semantic search: apps/studybible-flutter/rust/src/api/semantic.rs). Input is expected
/// already search-normalized (lowercase, ё→е) exactly as the Rust side feeds it.
/// Parity is proven against the rust-stemmers dump fixture stems_rust.tsv.
/// </summary>
public static class SnowballStemmer
{
    /// <summary>Stem one word with the English (Porter2) snowball algorithm.</summary>
    public static string StemEnglish(string word) => EnglishStemmer.Stem(word);

    /// <summary>Stem one word with the Russian snowball algorithm.</summary>
    public static string StemRussian(string word) => RussianStemmer.Stem(word);

    /// <summary>Cyrillic-aware dispatch used by the oracle: Russian when any Cyrillic letter, English otherwise.</summary>
    public static string StemAuto(string word)
    {
        foreach (var c in word)
        {
            if (c is >= '\u0430' and <= '\u044F' or 'ё')
            {
                return StemRussian(word);
            }
        }
        return StemEnglish(word);
    }

    private static class EnglishStemmer
    {
        private static readonly Dictionary<string, string> Exception1 = new()
        {
            ["skis"] = "ski", ["skies"] = "sky", ["dying"] = "die", ["lying"] = "lie",
            ["tying"] = "tie", ["idly"] = "idl", ["gently"] = "gentl", ["ugly"] = "ugli",
            ["early"] = "earli", ["only"] = "onli", ["singly"] = "singl",
        };

        private static readonly HashSet<string> ExceptionInvariant = new()
        {
            "sky", "news", "howe", "atlas", "cosmos", "bias", "andes",
        };

        private static readonly HashSet<string> Exception2 = new()
        {
            "inning", "outing", "canning", "herring", "earring", "proceed", "exceed", "succeed",
        };

        private static bool IsVowel(char[] w, int i) =>
            w[i] is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';

        public static string Stem(string input)
        {
            if (input.Length <= 2)
            {
                return input;
            }
            if (Exception1.TryGetValue(input, out var ex))
            {
                return ex;
            }
            if (ExceptionInvariant.Contains(input))
            {
                return input;
            }
            var w = input.ToCharArray();
            // Prelude: initial y or y after a vowel → Y (consonant marker).
            if (w[0] == 'y')
            {
                w[0] = 'Y';
            }
            for (var i = 1; i < w.Length; i++)
            {
                if (w[i] == 'y' && IsVowel(w, i - 1))
                {
                    w[i] = 'Y';
                }
            }
            // Exceptional R1: gener/commun/arsen prefixes (snowball A_0 among).
            var r1 = RegionAfterFirstVowelNonVowel(w, 0);
            if (input.StartsWith("gener", StringComparison.Ordinal) || input.StartsWith("arsen", StringComparison.Ordinal))
            {
                r1 = 5;
            }
            else if (input.StartsWith("commun", StringComparison.Ordinal))
            {
                r1 = 6;
            }
            var r2 = RegionAfterFirstVowelNonVowel(w, r1);
            Step0(ref w);
            Step1A(ref w);
            var current = new string(w);
            if (Exception2.Contains(current))
            {
                return Postlude(current);
            }
            Step1B(ref w, r1);
            Step1C(ref w);
            Step2(ref w, r1);
            Step3(ref w, r1, r2);
            Step4(ref w, r2);
            Step5(ref w, r1, r2);
            return Postlude(new string(w));
        }

        private static string Postlude(string s) => s.Replace('Y', 'y');

        /// <summary>Index just after the first non-vowel that follows a vowel, scanning from <paramref name="start"/>; end of word when absent.</summary>
        private static int RegionAfterFirstVowelNonVowel(char[] w, int start)
        {
            for (var i = Math.Max(start, 0) + 1; i < w.Length; i++)
            {
                if (!IsVowel(w, i) && IsVowel(w, i - 1))
                {
                    return i + 1;
                }
            }
            return w.Length;
        }

        private static bool InRegion(int regionStart, int wordLen, int suffixStart) =>
            suffixStart >= regionStart;

        private static bool EndsWith(char[] w, string suffix) =>
            w.Length >= suffix.Length && new string(w, w.Length - suffix.Length, suffix.Length) == suffix;

        private static bool ReplaceSuffix(ref char[] w, string suffix, string replacement)
        {
            if (!EndsWith(w, suffix))
            {
                return false;
            }
            var stem = new string(w, 0, w.Length - suffix.Length);
            w = (stem + replacement).ToCharArray();
            return true;
        }

        private static bool DeleteSuffix(ref char[] w, string suffix) => ReplaceSuffix(ref w, suffix, string.Empty);

        private static bool ContainsVowel(char[] w, int end)
        {
            for (var i = 0; i < end; i++)
            {
                if (IsVowel(w, i))
                {
                    return true;
                }
            }
            return false;
        }

        private static void Step0(ref char[] w)
        {
            foreach (var s in new[] { "'s'", "'s", "'" })
            {
                if (DeleteSuffix(ref w, s))
                {
                    return;
                }
            }
        }

        private static void Step1A(ref char[] w)
        {
            if (ReplaceSuffix(ref w, "sses", "ss"))
            {
                return;
            }
            if (EndsWith(w, "ied") || EndsWith(w, "ies"))
            {
                var stemLen = w.Length - 3;
                var replacement = stemLen > 1 ? "i" : "ie";
                ReplaceSuffix(ref w, new string(w, w.Length - 3, 3), replacement);
                return;
            }
            if (EndsWith(w, "us") || EndsWith(w, "ss"))
            {
                return;
            }
            if (EndsWith(w, "s") && w.Length >= 3 && ContainsVowel(w, w.Length - 2))
            {
                DeleteSuffix(ref w, "s");
            }
        }

        private static void Step1B(ref char[] w, int r1)
        {
            foreach (var s in new[] { "eedly", "eed" })
            {
                if (EndsWith(w, s))
                {
                    if (InRegion(r1, w.Length, w.Length - s.Length))
                    {
                        ReplaceSuffix(ref w, s, "ee");
                    }
                    return;
                }
            }
            foreach (var s in new[] { "ingly", "edly", "ing", "ed" })
            {
                if (!EndsWith(w, s))
                {
                    continue;
                }
                var stemLen = w.Length - s.Length;
                if (!ContainsVowel(w, stemLen))
                {
                    return;
                }
                DeleteSuffix(ref w, s);
                if (EndsWith(w, "at") || EndsWith(w, "bl") || EndsWith(w, "iz"))
                {
                    var extended = new char[w.Length + 1];
                    Array.Copy(w, extended, w.Length);
                    extended[w.Length] = 'e';
                    w = extended;
                    return;
                }
                if (w.Length >= 2 && IsDoubleEnd(w))
                {
                    var shrunk = new char[w.Length - 1];
                    Array.Copy(w, shrunk, shrunk.Length);
                    w = shrunk;
                    return;
                }
                if (IsShortWord(w, r1))
                {
                    var extended = new char[w.Length + 1];
                    Array.Copy(w, extended, w.Length);
                    extended[w.Length] = 'e';
                    w = extended;
                }
                return;
            }
        }

        private static bool IsDoubleEnd(char[] w)
        {
            var c = w[w.Length - 1];
            return c is 'b' or 'd' or 'f' or 'g' or 'm' or 'n' or 'p' or 'r' or 't'
                && w[w.Length - 2] == c;
        }

        /// <summary>Non-vowel + vowel + final non-vowel other than w/x/Y, or word-initial vowel + non-vowel.</summary>
        private static bool EndsShortSyllable(char[] w)
        {
            var n = w.Length;
            if (n >= 3)
            {
                return !IsVowel(w, n - 3) && IsVowel(w, n - 2) && IsShortFinalConsonant(w[n - 1]);
            }
            if (n == 2)
            {
                return IsVowel(w, 0) && !IsVowel(w, 1);
            }
            return false;
        }

        private static bool IsShortFinalConsonant(char c) =>
            !(c is 'a' or 'e' or 'i' or 'o' or 'u' or 'y' or 'w' or 'x' or 'Y');

        private static bool IsShortWord(char[] w, int r1) => r1 >= w.Length && EndsShortSyllable(w);

        private static void Step1C(ref char[] w)
        {
            var n = w.Length;
            if (n >= 3 && (w[n - 1] is 'y' or 'Y') && !IsVowel(w, n - 2))
            {
                w[n - 1] = 'i';
            }
        }

        private static readonly (string Suffix, string Replacement)[] Step2Rules =
        {
            ("ization", "ize"), ("ational", "ate"), ("ousness", "ous"), ("iveness", "ive"),
            ("fulness", "ful"), ("tional", "tion"), ("biliti", "ble"), ("lessli", "less"),
            ("entli", "ent"), ("ation", "ate"), ("alism", "al"), ("aliti", "al"),
            ("ousli", "ous"), ("iviti", "ive"), ("fulli", "ful"), ("enci", "ence"),
            ("anci", "ance"), ("abli", "able"), ("izer", "ize"), ("ator", "ate"),
            ("alli", "al"), ("bli", "ble"),
        };

        private static void Step2(ref char[] w, int r1)
        {
            // Snowball among semantics: only the longest matching suffix is tested,
            // no fallback to a shorter one when its condition fails.
            var longest = string.Empty;
            foreach (var (suffix, _) in Step2Rules)
            {
                if (suffix.Length > longest.Length && EndsWith(w, suffix))
                {
                    longest = suffix;
                }
            }
            foreach (var extra in new[] { "ogi", "li" })
            {
                if (extra.Length > longest.Length && EndsWith(w, extra))
                {
                    longest = extra;
                }
            }
            if (longest.Length == 0 || !InRegion(r1, w.Length, w.Length - longest.Length))
            {
                return;
            }
            if (longest == "ogi")
            {
                if (w.Length >= 4 && w[w.Length - 4] == 'l')
                {
                    ReplaceSuffix(ref w, "ogi", "og");
                }
                return;
            }
            if (longest == "li")
            {
                if (w.Length >= 3 && w[w.Length - 3] is 'c' or 'd' or 'e' or 'g' or 'h' or 'k' or 'm' or 'n' or 'r' or 't')
                {
                    DeleteSuffix(ref w, "li");
                }
                return;
            }
            foreach (var (suffix, replacement) in Step2Rules)
            {
                if (suffix == longest)
                {
                    ReplaceSuffix(ref w, suffix, replacement);
                    return;
                }
            }
        }

        private static readonly (string Suffix, string Replacement)[] Step3Rules =
        {
            ("ational", "ate"), ("tional", "tion"), ("alize", "al"),
            ("icate", "ic"), ("iciti", "ic"), ("ical", "ic"),
            ("ful", ""), ("ness", ""), ("ative", "r2"),
        };

        private static void Step3(ref char[] w, int r1, int r2)
        {
            // Longest-match-only semantics as in step 2; ative additionally requires R2.
            var longest = string.Empty;
            foreach (var (suffix, _) in Step3Rules)
            {
                if (suffix.Length > longest.Length && EndsWith(w, suffix))
                {
                    longest = suffix;
                }
            }
            if (longest.Length == 0 || !InRegion(r1, w.Length, w.Length - longest.Length))
            {
                return;
            }
            foreach (var (suffix, replacement) in Step3Rules)
            {
                if (suffix != longest)
                {
                    continue;
                }
                if (replacement == "r2")
                {
                    if (InRegion(r2, w.Length, w.Length - suffix.Length))
                    {
                        DeleteSuffix(ref w, suffix);
                    }
                    return;
                }
                ReplaceSuffix(ref w, suffix, replacement);
                return;
            }
        }

        private static readonly string[] Step4Suffixes =
        {
            "ement", "ance", "ence", "able", "ible", "ment", "ant", "ent", "ism",
            "ate", "iti", "ous", "ive", "ize", "al", "er", "ic",
        };

        private static void Step4(ref char[] w, int r2)
        {
            // Longest-match-only: "agreement" matches ement (not in R2) and never retried as ent.
            var longest = string.Empty;
            foreach (var suffix in Step4Suffixes)
            {
                if (suffix.Length > longest.Length && EndsWith(w, suffix))
                {
                    longest = suffix;
                }
            }
            if ("ion".Length > longest.Length && EndsWith(w, "ion"))
            {
                longest = "ion";
            }
            if (longest.Length == 0 || !InRegion(r2, w.Length, w.Length - longest.Length))
            {
                return;
            }
            if (longest == "ion")
            {
                if (w.Length >= 4 && w[w.Length - 4] is 's' or 't')
                {
                    DeleteSuffix(ref w, "ion");
                }
                return;
            }
            DeleteSuffix(ref w, longest);
        }

        private static void Step5(ref char[] w, int r1, int r2)
        {
            if (EndsWith(w, "e"))
            {
                var start = w.Length - 1;
                if (InRegion(r2, w.Length, start))
                {
                    DeleteSuffix(ref w, "e");
                    return;
                }
                if (InRegion(r1, w.Length, start))
                {
                    // Delete unless the letter before e ends a short syllable.
                    var stem = new char[w.Length - 1];
                    Array.Copy(w, stem, stem.Length);
                    if (!EndsShortSyllable(stem))
                    {
                        DeleteSuffix(ref w, "e");
                    }
                    return;
                }
                return;
            }
            if (EndsWith(w, "l") && InRegion(r2, w.Length, w.Length - 1)
                && w.Length >= 2 && w[w.Length - 2] == 'l')
            {
                DeleteSuffix(ref w, "l");
            }
        }
    }

    private static class RussianStemmer
    {
        // Port of rust-stemmers snowball/algorithms/russian.rs: all backwards matching in
        // step 1, the и-removal and tidy-up runs with limit_backward = pV, so a suffix and
        // the а/я test before it must both start at or after pV. Every among is longest-match.

        private static bool IsVowel(char c) => c is 'а' or 'е' or 'и' or 'о' or 'у' or 'ы' or 'э' or 'ю' or 'я';

        private static readonly (string Suffix, int Group)[] PerfectiveGerund =
        {
            ("ившись", 2), ("ывшись", 2), ("вшись", 1), ("ивши", 2), ("ывши", 2),
            ("вши", 1), ("ив", 2), ("ыв", 2), ("в", 1),
        };

        private static readonly string[] Adjectival =
        {
            "ыми", "ими", "его", "ого", "ему", "ому",
            "ых", "их", "ую", "юю", "ею", "ою", "яя", "ая", "ые", "ее", "ие", "ое",
            "ый", "ей", "ий", "ой", "ым", "ем", "им", "ом",
        };

        private static readonly (string Suffix, int Group)[] Participle =
        {
            ("ивш", 2), ("ывш", 2), ("ующ", 2), ("вш", 1), ("ющ", 1), ("щ", 1), ("ем", 1), ("нн", 1),
        };

        private static readonly string[] Reflexive = { "сь", "ся" };

        private static readonly (string Suffix, int Group)[] Verb =
        {
            ("уйте", 2), ("ейте", 2), ("ыть", 2), ("ить", 2), ("уют", 2), ("ует", 2),
            ("ены", 2), ("ыла", 2), ("ила", 2), ("ена", 2), ("ете", 1), ("ите", 2),
            ("йте", 1), ("ыли", 2), ("или", 2), ("ыло", 2), ("ило", 2), ("ено", 2),
            ("нно", 1), ("ешь", 1), ("ишь", 2), ("ют", 1), ("ят", 2), ("ет", 1),
            ("ит", 2), ("ны", 1), ("ть", 1), ("ую", 2), ("ю", 2), ("ла", 1), ("на", 1),
            ("ли", 1), ("уй", 2), ("ей", 2), ("й", 1), ("ыл", 2), ("ил", 2), ("л", 1),
            ("ым", 2), ("ем", 1), ("им", 2), ("ен", 2), ("н", 1), ("ло", 1), ("но", 1), ("ыт", 2),
        };

        private static readonly string[] Noun =
        {
            "иями", "ями", "ами", "иям", "ией", "ья", "ия", "ье", "ие", "еи", "ии",
            "ях", "иях", "ах", "ью", "ию", "ев", "ов", "ям", "ам", "ем", "ием", "ом",
            "у", "ы", "ь", "ю", "я", "а", "е", "и", "й", "ей", "ий", "ой", "о",
        };

        private static readonly string[] Derivational = { "ость", "ост" };

        public static string Stem(string input)
        {
            if (input.Length <= 2)
            {
                return input;
            }
            var w = input;
            var pV = AfterFirstVowel(w);
            var p2 = RegionP2(w, pV);

            // Step 1.
            if (!TryPerfectiveGerund(ref w, pV))
            {
                TryDeleteLongest(ref w, Reflexive, pV);
                if (TryDeleteLongest(ref w, Adjectival, pV))
                {
                    TryGrouped(ref w, Participle, pV, out _);
                }
                else if (!TryGrouped(ref w, Verb, pV, out _))
                {
                    TryDeleteLongest(ref w, Noun, pV);
                }
            }
            // Step 2: final и inside RV.
            if (w.EndsWith("и", StringComparison.Ordinal) && w.Length - 1 >= pV)
            {
                w = w.Substring(0, w.Length - 1);
            }
            // Step 3: derivational in R2 (suffix must also start at or after pV by the among limit).
            foreach (var suffix in Derivational)
            {
                if (w.EndsWith(suffix, StringComparison.Ordinal))
                {
                    var stemLen = w.Length - suffix.Length;
                    if (stemLen >= pV && stemLen >= p2)
                    {
                        w = w.Substring(0, stemLen);
                    }
                    break;
                }
            }
            // Step 4 (tidy-up, longest match among ейше/ейш/ь/н within pV).
            w = TidyUp(w, pV);
            return w;
        }

        private static string TidyUp(string w, int pV)
        {
            string? matched = null;
            var group = 0;
            foreach (var (suffix, g) in new[] { ("ейше", 1), ("ейш", 1), ("ь", 3), ("н", 2) })
            {
                if (w.EndsWith(suffix, StringComparison.Ordinal)
                    && w.Length - suffix.Length >= pV
                    && (matched == null || suffix.Length > matched.Length))
                {
                    matched = suffix;
                    group = g;
                }
            }
            if (matched == null)
            {
                return w;
            }
            if (group == 1)
            {
                // Superlative: delete, then undouble a trailing нн when both н are inside the limit.
                var stem = w.Substring(0, w.Length - matched.Length);
                if (stem.EndsWith("нн", StringComparison.Ordinal) && stem.Length - 2 >= pV)
                {
                    stem = stem.Substring(0, stem.Length - 1);
                }
                return stem;
            }
            if (group == 2)
            {
                // Final н: delete only when preceded by another н inside the limit.
                var stemLen = w.Length - 1;
                if (stemLen >= 1 && w[stemLen - 1] == 'н' && stemLen - 1 >= pV)
                {
                    return w.Substring(0, stemLen);
                }
                return w;
            }
            // Soft sign.
            return w.Substring(0, w.Length - 1);
        }

        private static int AfterFirstVowel(string w)
        {
            for (var i = 0; i < w.Length; i++)
            {
                if (IsVowel(w[i]))
                {
                    return i + 1;
                }
            }
            return w.Length;
        }

        /// <summary>p2 of the generated mark_regions: from pV — gopast non-vowel, gopast vowel, gopast non-vowel.</summary>
        private static int RegionP2(string w, int pV)
        {
            var i = pV;
            while (i < w.Length && IsVowel(w[i]))
            {
                i++;
            }
            if (i < w.Length)
            {
                i++; // past the non-vowel
            }
            while (i < w.Length && !IsVowel(w[i]))
            {
                i++;
            }
            if (i < w.Length)
            {
                i++; // past the vowel
            }
            while (i < w.Length && IsVowel(w[i]))
            {
                i++;
            }
            if (i < w.Length)
            {
                i++; // past the non-vowel
            }
            return Math.Min(i, w.Length);
        }

        private static bool TryPerfectiveGerund(ref string w, int pV)
        {
            foreach (var (suffix, group) in PerfectiveGerund)
            {
                if (!w.EndsWith(suffix, StringComparison.Ordinal))
                {
                    continue;
                }
                var stemLen = w.Length - suffix.Length;
                if (stemLen < pV)
                {
                    continue; // outside the backward limit the suffix never matches
                }
                if (group == 1 && !PrecededByAYa(w, stemLen, pV))
                {
                    return false; // longest fitting match failed its test — no fallback
                }
                w = w.Substring(0, stemLen);
                return true;
            }
            return false;
        }

        /// <summary>The а/я test before a group-1 suffix, itself confined to the pV limit like snowball eq_s_b.</summary>
        private static bool PrecededByAYa(string w, int stemLen, int pV)
        {
            if (stemLen - 1 < pV || stemLen == 0)
            {
                return false;
            }
            return w[stemLen - 1] is 'а' or 'я';
        }

        private static bool TryGrouped(ref string w, (string Suffix, int Group)[] rules, int pV, out bool matched)
        {
            matched = false;
            // Rules are ordered longest-first within equal prefixes; pick the longest matching suffix.
            string? longest = null;
            var longestGroup = 0;
            foreach (var (suffix, group) in rules)
            {
                if (w.EndsWith(suffix, StringComparison.Ordinal)
                    && w.Length - suffix.Length >= pV
                    && (longest == null || suffix.Length > longest.Length))
                {
                    longest = suffix;
                    longestGroup = group;
                }
            }
            if (longest == null)
            {
                return false;
            }
            matched = true;
            var stemLen = w.Length - longest.Length;
            if (longestGroup == 1 && !PrecededByAYa(w, stemLen, pV))
            {
                return false;
            }
            w = w.Substring(0, stemLen);
            return true;
        }

        private static bool TryDeleteLongest(ref string w, string[] suffixes, int pV)
        {
            string? longest = null;
            foreach (var suffix in suffixes)
            {
                if (w.EndsWith(suffix, StringComparison.Ordinal)
                    && w.Length - suffix.Length >= pV
                    && (longest == null || suffix.Length > longest.Length))
                {
                    longest = suffix;
                }
            }
            if (longest == null)
            {
                return false;
            }
            var stemLen = w.Length - longest.Length;
            if (stemLen < pV)
            {
                return false;
            }
            w = w.Substring(0, stemLen);
            return true;
        }
    }
}
