using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace StudyBible.Core;

/// <summary>Query lexeme kinds: word | prefix | phrase | glob.</summary>
public enum SearchTermKind
{
    Word,
    Prefix,
    Phrase,
    Glob,
}

public readonly record struct SearchTerm(SearchTermKind Kind, string Value);

/// <summary>
/// Search query operators (<c>"…"</c> phrase, <c>w*</c> prefix, <c>?</c> and inner
/// <c>*</c> — glob). Port of lib/search_norm.dart (itself a mirror of
/// crates/studybible-store search) — pure domain logic, living in Core because it
/// has zero IO (see docs deviation note).
/// Normalization rules version («2»: Hebrew final forms, maqaf → space, ς→σ).
/// </summary>
public static class SearchQuery
{
    public const string NormVersion = "2";

    /// <summary>Alphanumeric runs of normalized text — like unicode61 tokens
    /// («свет.» → «свет»). Hand-scanned instead of <c>[\p{L}\p{N}]+</c>: the regex
    /// was the single most expensive part of the full-module scan (M8, 31k verses).</summary>
    public static List<string> NormTokens(string norm)
    {
        var result = new List<string>();
        var i = 0;
        while (i < norm.Length)
        {
            var len = TokenCharLength(norm, i);
            if (len == 0)
            {
                i++;
                continue;
            }
            var start = i;
            i += len;
            for (var next = TokenCharLength(norm, i); next != 0; next = TokenCharLength(norm, i))
            {
                i += next;
            }
            result.Add(norm.Substring(start, i - start));
        }
        return result;
    }

    /// <summary>Length of the letter/number char at <paramref name="i"/> (2 for a
    /// surrogate pair that forms one letter), 0 when the char is not a token char.</summary>
    private static int TokenCharLength(string s, int i)
    {
        if (i >= s.Length)
        {
            return 0;
        }
        var c = s[i];
        if (char.IsLetterOrDigit(c))
        {
            return 1;
        }
        return char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])
            && Rune.IsLetterOrDigit(new Rune(c, s[i + 1])) ? 2 : 0;
    }

    /// <summary>Parse a query into lexemes; <c>?</c> or <c>*</c> inside a word make a glob.</summary>
    public static List<SearchTerm> Parse(string query)
    {
        var terms = new List<SearchTerm>();
        var i = 0;
        while (i < query.Length)
        {
            var c = query[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (c == '"')
            {
                i++;
                var buf = new StringBuilder();
                while (i < query.Length && query[i] != '"')
                {
                    buf.Append(query[i]);
                    i++;
                }
                if (i < query.Length)
                {
                    i++; // closing quote
                }
                var norm = string.Join(' ', NormTokens(Normalize.ForSearch(buf.ToString())));
                if (norm.Length > 0)
                {
                    terms.Add(new SearchTerm(SearchTermKind.Phrase, norm));
                }
                continue;
            }
            var tok = new StringBuilder();
            while (i < query.Length && !char.IsWhiteSpace(query[i]) && query[i] != '"')
            {
                tok.Append(query[i]);
                i++;
            }
            var normTok = Normalize.ForSearch(tok.ToString()).Trim();
            if (normTok.Length == 0)
            {
                continue;
            }
            var stem = Regex.Replace(normTok, "\\*+$", "");
            if (normTok.EndsWith('*') && stem.Length > 0 && !stem.Contains('*') && !stem.Contains('?'))
            {
                terms.Add(new SearchTerm(SearchTermKind.Prefix, stem));
            }
            else if (normTok.Contains('*') || normTok.Contains('?'))
            {
                terms.Add(new SearchTerm(SearchTermKind.Glob, normTok));
            }
            else
            {
                terms.Add(new SearchTerm(SearchTermKind.Word, normTok));
            }
        }
        return terms;
    }

    /// <summary>FTS5 MATCH for lexemes without glob.</summary>
    public static string FtsQuery(List<SearchTerm> terms)
    {
        var parts = new List<string>();
        foreach (var t in terms)
        {
            var escaped = t.Value.Replace("\"", "\"\"");
            parts.Add(t.Kind == SearchTermKind.Prefix ? $"\"{escaped}\"*" : $"\"{escaped}\"");
        }
        return string.Join(" AND ", parts);
    }

    /// <summary>Glob <c>*</c>/<c>?</c> over one word — two-pointer matcher with
    /// backtracking to the last <c>*</c>.</summary>
    public static bool GlobWord(string pat, string word) => GlobWord(pat.AsSpan(), word.AsSpan());

    private static bool GlobWord(ReadOnlySpan<char> pat, ReadOnlySpan<char> word)
    {
        var i = 0;
        var j = 0;
        var star = -1;
        var mark = 0;
        while (j < word.Length)
        {
            if (i < pat.Length && (pat[i] == '?' || pat[i] == word[j]))
            {
                i++;
                j++;
            }
            else if (i < pat.Length && pat[i] == '*')
            {
                star = i;
                mark = j;
                i++;
            }
            else if (star >= 0)
            {
                i = star + 1;
                mark++;
                j = mark;
            }
            else
            {
                return false;
            }
        }
        while (i < pat.Length && pat[i] == '*')
        {
            i++;
        }
        return i == pat.Length;
    }

    private static bool TokenEquals(string s, int start, int len, string value) =>
        s.AsSpan(start, len).SequenceEqual(value.AsSpan());

    private static bool WordMatches(SearchTerm t, string s, int start, int len) => t.Kind switch
    {
        SearchTermKind.Word => TokenEquals(s, start, len, t.Value),
        SearchTermKind.Prefix => s.AsSpan(start, len).StartsWith(t.Value.AsSpan(), StringComparison.Ordinal),
        SearchTermKind.Glob => GlobWord(t.Value.AsSpan(), s.AsSpan(start, len)),
        _ => false,
    };

    /// <summary>
    /// Check normalized verse text against all lexemes (AND); on match — a snippet:
    /// text with <c>[</c> <c>]</c> around matched words.
    /// </summary>
    public static string? ScanMatch(string norm, List<SearchTerm> terms)
    {
        Span<int> pairs = stackalloc int[StackTokens * 2];
        var capacity = StackTokens;
        var count = 0;
        var i = 0;
        while (i < norm.Length)
        {
            var len = TokenCharLength(norm, i);
            if (len == 0)
            {
                i++;
                continue;
            }
            var start = i;
            i += len;
            for (var next = TokenCharLength(norm, i); next != 0; next = TokenCharLength(norm, i))
            {
                i += next;
            }
            if (count == capacity)
            {
                capacity *= 2;
                var bigger = new int[capacity * 2];
                pairs.CopyTo(bigger);
                pairs = bigger;
            }
            pairs[count * 2] = start;
            pairs[count * 2 + 1] = i - start;
            count++;
        }
        var tokens = pairs;
        foreach (var t in terms)
        {
            if (!TermMatches(t, norm, tokens, count))
            {
                return null;
            }
        }
        var mark = new bool[count];
        foreach (var t in terms)
        {
            MarkTerm(t, norm, tokens, count, mark);
        }
        var b = new StringBuilder();
        for (var k = 0; k < count; k++)
        {
            if (b.Length > 0)
            {
                b.Append(' ');
            }
            var start = tokens[k * 2];
            var len = tokens[k * 2 + 1];
            if (mark[k])
            {
                b.Append('[');
            }
            b.Append(norm, start, len);
            if (mark[k])
            {
                b.Append(']');
            }
        }
        return b.ToString();
    }

    private const int StackTokens = 128;

    private static bool TermMatches(SearchTerm t, string norm, ReadOnlySpan<int> tokens, int count)
    {
        if (t.Kind == SearchTermKind.Phrase)
        {
            return PhraseStart(t.Value.Split(' '), norm, tokens, count, 0) >= 0;
        }
        for (var k = 0; k < count; k++)
        {
            if (WordMatches(t, norm, tokens[k * 2], tokens[k * 2 + 1]))
            {
                return true;
            }
        }
        return false;
    }

    private static void MarkTerm(SearchTerm t, string norm, ReadOnlySpan<int> tokens, int count, bool[] mark)
    {
        if (t.Kind == SearchTermKind.Phrase)
        {
            var ph = t.Value.Split(' ');
            for (var at = PhraseStart(ph, norm, tokens, count, 0); at >= 0; at = PhraseStart(ph, norm, tokens, count, at + 1))
            {
                for (var k = 0; k < ph.Length; k++)
                {
                    mark[at + k] = true;
                }
            }
            return;
        }
        for (var k = 0; k < count; k++)
        {
            if (WordMatches(t, norm, tokens[k * 2], tokens[k * 2 + 1]))
            {
                mark[k] = true;
            }
        }
    }

    /// <summary>First token index at or after <paramref name="from"/> where the phrase words start, -1 if none.</summary>
    private static int PhraseStart(string[] ph, string norm, ReadOnlySpan<int> tokens, int count, int from)
    {
        for (var k = 0; k < ph.Length; k++)
        {
            if (ph[k].Length == 0)
            {
                return -1;
            }
        }
        for (var i = from; i <= count - ph.Length; i++)
        {
            var eq = true;
            for (var k = 0; k < ph.Length; k++)
            {
                if (!TokenEquals(norm, tokens[(i + k) * 2], tokens[(i + k) * 2 + 1], ph[k]))
                {
                    eq = false;
                    break;
                }
            }
            if (eq)
            {
                return i;
            }
        }
        return -1;
    }
}
