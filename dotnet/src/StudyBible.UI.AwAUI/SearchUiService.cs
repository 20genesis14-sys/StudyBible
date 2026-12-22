using System;
using System.Collections.Generic;
using System.Linq;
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
/// Outcome of the «{id}-strongs» layer resolution: the opened layer reader (owned here — dispose
/// with the search run), the fitting layer or null, the hash-mismatch flag of the oracle and the
/// winning candidate path for diagnostics.
/// </summary>
public sealed class ResolvedStrongLayer : IDisposable
{
    public ResolvedStrongLayer(ModuleReader? reader, StrongLayerReader? layer, bool mismatch, string? path)
    {
        Reader = reader;
        Layer = layer;
        Mismatch = mismatch;
        Path = path;
    }

    public ModuleReader? Reader { get; }

    public StrongLayerReader? Layer { get; }

    public bool Mismatch { get; }

    public string? Path { get; }

    public void Dispose() => Reader?.Dispose();
}

/// <summary>
/// Search screen service (Stage 4 M2): the lexical engine (FtsSearch over the embedded FTS5
/// index or the scan fallback), the notes scan, the reverse Strong-number search and the
/// canon-section filtering of the oracle search_screen.dart. The query language is exactly
/// what SearchQuery/FtsSearch accept (OQ 112, owner decision 22 Dec): whitespace-ANDed words,
/// AND/OR/NOT operators, a leading `-` negating a term or group, parentheses, "quoted phrases",
/// trailing-star prefixes and * / ? globs. Syntax errors never throw: the search answers empty.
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
        // Oracle lexicon.dart:130 — ASCII letters only; «G3056ж» is not a Strong number.
        if (tail.Length == 1 && rawSuffix is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z')))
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

    /// <summary>Which empty-result explanation the oracle shows (search_screen.dart _emptyNotice).</summary>
    public enum EmptyNotice
    {
        /// <summary>The scoped list is non-empty or the omnibox shows a reference card — no notice.</summary>
        None,

        /// <summary>A Strong-number search found nothing — the translation may lack the markup.</summary>
        Strong,

        /// <summary>Plain «Nothing found».</summary>
        Plain,
    }

    /// <summary>
    /// Empty-notice decision of the oracle (_emptyNotice): the input count is the SCOPED hit
    /// count, so a scope chip that empties the visible list re-explains itself exactly like the
    /// oracle recomputing _emptyNotice on the chip tap.
    /// </summary>
    public static EmptyNotice EmptyNoticeOf(int scopedHitCount, bool strong, bool hasRefCard)
    {
        if (scopedHitCount > 0 || hasRefCard)
        {
            return EmptyNotice.None;
        }
        return strong ? EmptyNotice.Strong : EmptyNotice.Plain;
    }

    /// <summary>
    /// Resolve the «{id}-strongs» overlay layer of a module (oracle find_strongs_layer +
    /// strongs_layer_fits): the .sbz/.sb candidate beside the module file first, then
    /// «../work/strongs/layers/»; an unreadable candidate is skipped like in the oracle,
    /// the first readable one wins. The layer applies only when target_id + target_hash +
    /// tokenizer of its meta match the module (StrongLayerReader.Fits); a layer addressing
    /// this module id with a stale hash is reported as Mismatch, so the screen can say why
    /// the overlay is not in effect instead of silently falling back to the module markup.
    /// The returned holder owns the opened layer reader — dispose it with the search run.
    /// </summary>
    public static ResolvedStrongLayer ResolveStrongsLayer(ModuleReader module, string modulePath,
        string? cacheDirectory = null, long cacheBudget = 0)
    {
        var id = module.Meta.Id;
        var candidates = new List<string>();
        var dir = System.IO.Path.GetDirectoryName(modulePath);
        if (dir is not null)
        {
            candidates.Add(System.IO.Path.Combine(dir, id + "-strongs.sbz"));
            candidates.Add(System.IO.Path.Combine(dir, id + "-strongs.sb"));
            var parent = System.IO.Path.GetDirectoryName(dir);
            if (parent is not null)
            {
                candidates.Add(System.IO.Path.Combine(parent, "work", "strongs", "layers", id + "-strongs.sbz"));
                candidates.Add(System.IO.Path.Combine(parent, "work", "strongs", "layers", id + "-strongs.sb"));
            }
        }
        foreach (var candidate in candidates)
        {
            if (!System.IO.File.Exists(candidate))
            {
                continue;
            }
            ModuleReader layerReader;
            try
            {
                layerReader = ModuleReader.Open(candidate, cacheDirectory, cacheBudget);
            }
            catch (Exception)
            {
                // Unreadable candidates (foreign-codec .sbz, corrupt files) are skipped exactly
                // like the oracle — they must not shadow a working sibling candidate.
                continue;
            }
            var layer = new StrongLayerReader(layerReader);
            bool fits = layer.Fits(module);
            var raw = layerReader.Meta.Raw;
            bool addressed = raw.TryGetValue("target_id", out var target) && target == id;
            bool mismatch = addressed && !fits
                && raw.TryGetValue("target_hash", out var hash) && hash.Length > 0;
            return new ResolvedStrongLayer(layerReader, fits ? layer : null, mismatch, candidate);
        }
        return new ResolvedStrongLayer(null, null, false, null);
    }

    /// <summary>
    /// Books-view grouping of the oracle (search_screen.dart _booksView): hits grouped by book,
    /// books in canonical list order with out-of-canon codes at the end in appearance order,
    /// hits inside a book sorted by chapter then verse.
    /// </summary>
    public static List<(string Book, List<SearchUiHit> Hits)> GroupByBooks(IEnumerable<SearchUiHit> hits)
    {
        var byBook = new Dictionary<string, List<SearchUiHit>>(StringComparer.Ordinal);
        var appearance = new List<string>();
        foreach (var hit in hits)
        {
            if (!byBook.TryGetValue(hit.Book, out var list))
            {
                list = new List<SearchUiHit>();
                byBook[hit.Book] = list;
                appearance.Add(hit.Book);
            }
            list.Add(hit);
        }
        var order = appearance.ToList();
        order.Sort((a, b) =>
        {
            var ia = CanonOrder(a);
            var ib = CanonOrder(b);
            if (ia < 0 && ib < 0)
            {
                return appearance.IndexOf(a).CompareTo(appearance.IndexOf(b));
            }
            if (ia < 0)
            {
                return 1;
            }
            if (ib < 0)
            {
                return -1;
            }
            return ia.CompareTo(ib);
        });
        var result = new List<(string, List<SearchUiHit>)>(order.Count);
        foreach (var code in order)
        {
            var list = byBook[code];
            list.Sort((x, y) => x.Chapter != y.Chapter
                ? x.Chapter.CompareTo(y.Chapter)
                : x.Verse.CompareTo(y.Verse));
            result.Add((code, (List<SearchUiHit>)list));
        }
        return result;
    }

    /// <summary>
    /// Split an engine snippet into (text, matched) runs at the [ ] markers, so the screen can
    /// highlight the matched words instead of showing the brackets. Edge cases stay literal:
    /// an unclosed «[» renders as text to the end, an empty «[]» renders as the two bracket
    /// characters unhighlighted (the engine never emits either — they can only come from the
    /// verse text itself). Highlighting is a .NET addition over the oracle, which prints the
    /// raw snippet; the trade-off (brackets of the verse text itself are read as markers) is
    /// recorded in DECISIONS "Stage 4 — search UI".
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
            if (close == open + 1)
            {
                // Empty «[]» is not a match marker — keep both brackets visible as plain text.
                runs.Add(("[]", false));
                pos = close + 1;
                continue;
            }
            runs.Add((snippet.Substring(open + 1, close - open - 1), true));
            pos = close + 1;
        }
        return runs;
    }
}
