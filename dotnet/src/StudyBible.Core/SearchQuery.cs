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

    private static readonly Regex TokenPattern = new("[\\p{L}\\p{N}]+", RegexOptions.Compiled);

    /// <summary>Alphanumeric runs of normalized text — like unicode61 tokens
    /// («свет.» → «свет»).</summary>
    public static List<string> NormTokens(string norm)
    {
        var result = new List<string>();
        foreach (Match m in TokenPattern.Matches(norm))
        {
            result.Add(m.Value);
        }
        return result;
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
    public static bool GlobWord(string pat, string word)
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

    private static bool WordMatches(SearchTerm t, string w) => t.Kind switch
    {
        SearchTermKind.Word => w == t.Value,
        SearchTermKind.Prefix => w.StartsWith(t.Value, StringComparison.Ordinal),
        SearchTermKind.Glob => GlobWord(t.Value, w),
        _ => false,
    };

    /// <summary>
    /// Check normalized verse text against all lexemes (AND); on match — a snippet:
    /// text with <c>[</c> <c>]</c> around matched words.
    /// </summary>
    public static string? ScanMatch(string norm, List<SearchTerm> terms)
    {
        var words = NormTokens(norm);
        var mark = new bool[words.Count];
        foreach (var t in terms)
        {
            if (t.Kind == SearchTermKind.Phrase)
            {
                var ph = t.Value.Split(' ');
                var found = false;
                if (ph.Length <= words.Count)
                {
                    for (var i = 0; i <= words.Count - ph.Length; i++)
                    {
                        var eq = true;
                        for (var k = 0; k < ph.Length; k++)
                        {
                            if (words[i + k] != ph[k])
                            {
                                eq = false;
                                break;
                            }
                        }
                        if (eq)
                        {
                            for (var k = 0; k < ph.Length; k++)
                            {
                                mark[i + k] = true;
                            }
                            found = true;
                        }
                    }
                }
                if (!found)
                {
                    return null;
                }
            }
            else
            {
                var found = false;
                for (var i = 0; i < words.Count; i++)
                {
                    if (WordMatches(t, words[i]))
                    {
                        mark[i] = true;
                        found = true;
                    }
                }
                if (!found)
                {
                    return null;
                }
            }
        }
        var b = new StringBuilder();
        for (var i = 0; i < words.Count; i++)
        {
            if (b.Length > 0)
            {
                b.Append(' ');
            }
            if (mark[i])
            {
                b.Append('[');
            }
            b.Append(words[i]);
            if (mark[i])
            {
                b.Append(']');
            }
        }
        return b.ToString();
    }
}
