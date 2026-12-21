using System;
using System.Collections.Generic;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>Canon-section filter of the search results (oracle _SearchScope: all/ot/nt/book).</summary>
public enum SearchScope
{
    All,
    OldTestament,
    NewTestament,
    ThisBook,
}

/// <summary>One row of the search screen: a verse hit with the engine snippet ([ ] around matches).</summary>
public sealed record SearchUiHit(string Book, ushort Chapter, ushort Verse, string Snippet);

/// <summary>
/// Search screen service (Stage 4 M2): the lexical engine (FtsSearch over the embedded FTS5
/// index or the scan fallback), the notes scan, the reverse Strong-number search and the
/// canon-section filtering of the oracle search_screen.dart. The query language is exactly
/// what SearchQuery/FtsSearch accept: whitespace-ANDed words, "quoted phrases", trailing-star
/// prefixes and * / ? globs — FTS5 boolean operators (OR/NOT/parentheses) are NOT part of the
/// contract in either implementation and are treated as literal text.
/// </summary>
public static class SearchUiService
{
    /// <summary>Shown rows of a lexical search (oracle _searchLimit).</summary>
    public const int SearchLimit = 100;

    /// <summary>Rows pulled from the engine per run (oracle _fetchLimit).</summary>
    public const int FetchLimit = 500;

    /// <summary>Page of the reverse Strong search (oracle _strongPage).</summary>
    public const int StrongPage = 500;

    /// <summary>Safety cap of the Strong paging (oracle _strongFetchLimit).</summary>
    public const int StrongFetchLimit = 30000;

    /// <summary>Canon list order of a book code; -1 when the canon does not place it.</summary>
    public static int CanonOrder(string code)
    {
        if (!BookCode.TryCreate(code, out var parsed))
        {
            return -1;
        }
        var entry = BookCatalog.Builtin.ByCode(parsed);
        return entry?.Order(BookOrder.List) is { } order ? order : -1;
    }

    /// <summary>Scope predicate of the oracle: canon sections and the current book chip.</summary>
    public static bool MatchesScope(string book, SearchScope scope, string? thisBook)
    {
        switch (scope)
        {
            case SearchScope.All:
                return true;
            case SearchScope.OldTestament:
                var ot = CanonOrder(book);
                return ot >= 1 && ot <= 39;
            case SearchScope.NewTestament:
                return CanonOrder(book) >= 40;
            case SearchScope.ThisBook:
                return string.Equals(book, thisBook, StringComparison.Ordinal);
            default:
                return true;
        }
    }

    /// <summary>
    /// Strong-number query detection of the oracle omnibox (_directStrong): a single-token
    /// query that normalizeStrong accepts — «G3056», «h29», lists are excluded here exactly
    /// like in the oracle (a whitespace in the query disables the detection).
    /// </summary>
    public static string? DirectStrong(string query)
    {
        var s = query.Trim();
        if (s.Length == 0 || s.Contains(' '))
        {
            return null;
        }
        return NormalizeStrong(s);
    }

    /// <summary>
    /// Port of lexicon.dart normalizeStrong: «H29»/«G3056»/«H0029G» canonicalization —
    /// uppercase prefix, uW five-digit truncation, dStrong suffix rules (lowercase v..z of
    /// 4-digit codes stay lowercase). Null when the token is not a Strong number.
    /// </summary>
    public static string? NormalizeStrong(string s)
    {
        var parts = s.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }
        var outParts = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (NormalizeStrongOne(part) is not { } one)
            {
                return null;
            }
            outParts.Add(one);
        }
        return string.Join(' ', outParts);
    }

    private static string? NormalizeStrongOne(string s)
    {
        if (s.Length < 2 || (s[0] is not ('H' or 'h' or 'G' or 'g')))
        {
            return null;
        }
        var letter = char.ToUpperInvariant(s[0]);
        var digitsEnd = 1;
        while (digitsEnd < s.Length && s[digitsEnd] is >= '0' and <= '9')
        {
            digitsEnd++;
        }
        if (digitsEnd == 1)
        {
            return null;
        }
        var digits = s.Substring(1, digitsEnd - 1);
        var tail = s.Substring(digitsEnd);
        if (tail.Length > 1)
        {
            return null;
        }
        var rawSuffix = tail.Length == 1 ? tail[0] : '\0';
        if (tail.Length == 1 && !char.IsLetter(rawSuffix))
        {
            return null;
        }
        if (rawSuffix != '\0')
        {
            // dStrong: lowercase v..z of 4-digit codes are twins №22+ and never merge.
            var suffix = digits.Length == 4 && rawSuffix is >= 'v' and <= 'z'
                ? rawSuffix
                : char.ToUpperInvariant(rawSuffix);
            return letter + digits.PadLeft(4, '0') + suffix;
        }
        if (!int.TryParse(digits, out var num))
        {
            return null;
        }
        if (digits.Length == 5 && digits.EndsWith('0'))
        {
            num = int.Parse(digits.Substring(0, 4), System.Globalization.CultureInfo.InvariantCulture);
        }
        return letter + num.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Lexical or notes search over one module file. The caller picks the module path from the
    /// catalog; the reader is opened and closed inside the call, so a translation switch never
    /// pulls data out from under a running search.
    /// </summary>
    public static List<SearchUiHit> Search(string modulePath, string query, bool notes, int limit,
        string? cacheDirectory = null, long cacheBudget = 0)
    {
        using var module = ModuleReader.Open(modulePath, cacheDirectory, cacheBudget);
        return Search(module, query, notes, limit);
    }

    /// <summary>Search one opened module: FTS5/scan for verse text, the spans scan for notes.</summary>
    public static List<SearchUiHit> Search(ModuleReader module, string query, bool notes, int limit)
    {
        var hits = notes
            ? FtsSearch.SearchNotes(module, query, limit)
            : FtsSearch.Search(module, query, limit);
        var result = new List<SearchUiHit>(hits.Count);
        foreach (var hit in hits)
        {
            result.Add(new SearchUiHit(hit.Book, hit.Chapter, hit.Verse, hit.Snippet));
        }
        return result;
    }

    /// <summary>
    /// Reverse Strong-number search over one module file (oracle bridgeModuleStrongSearch):
    /// the windowed scan of StrongLayerReader with its uW/suffix fallback chain. The external
    /// *-strongs layer is resolved by the caller when the catalog carries one — the screen
    /// passes null exactly like the module-only fallback of the oracle.
    /// </summary>
    public static List<SearchUiHit> SearchStrong(ModuleReader module, string code, int offset, int limit, StrongLayerReader? layer = null)
    {
        var hits = StrongLayerReader.SearchStrongWindow(module, code, offset, limit, layer);
        var result = new List<SearchUiHit>(hits.Count);
        foreach (var hit in hits)
        {
            result.Add(new SearchUiHit(hit.Book, hit.Chapter, hit.Verse, hit.Snippet));
        }
        return result;
    }

    /// <summary>
    /// Split an engine snippet into (text, matched) runs at the [ ] markers, so the screen can
    /// highlight the matched words instead of showing the brackets.
    /// </summary>
    public static List<(string Text, bool Matched)> SnippetRuns(string snippet)
    {
        var runs = new List<(string, bool)>();
        var pos = 0;
        while (pos < snippet.Length)
        {
            var open = snippet.IndexOf('[', pos);
            if (open < 0)
            {
                runs.Add((snippet.Substring(pos), false));
                break;
            }
            if (open > pos)
            {
                runs.Add((snippet.Substring(pos, open - pos), false));
            }
            var close = snippet.IndexOf(']', open + 1);
            if (close < 0)
            {
                runs.Add((snippet.Substring(open), false));
                break;
            }
            runs.Add((snippet.Substring(open + 1, close - open - 1), true));
            pos = close + 1;
        }
        return runs;
    }
}
