using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>One verse hit of an embedded-FTS5 or scan search (mirrors Rust search::Hit).</summary>
public sealed record FtsHit(string Book, ushort Chapter, ushort Verse, string Snippet);

/// <summary>
/// Read-only FTS5 search over the module's embedded fts virtual table plus the scan
/// oracle used for glob terms and verification. Port of crates/studybible-store/src/search.rs
/// (M5): words normalized with Normalize.ForSearch and ANDed, quoted text is a phrase,
/// trailing-star word is a prefix, inner star/question is a glob — globs fall back to
/// the scan because FTS5 cannot express them. The embedded index is trusted only when
/// meta.norm_version matches SearchQuery.NormVersion, exactly like the Rust reader;
/// otherwise the scan path answers instead of a stale index.
/// </summary>
public static class FtsSearch
{
    /// <summary>Search one opened module; empty query or missing terms yield no hits.</summary>
    public static List<FtsHit> Search(ModuleReader module, string query, int limit)
    {
        var terms = SearchQuery.Parse(query);
        if (terms.Count == 0 || limit <= 0)
        {
            return new List<FtsHit>();
        }
        var normVersion = module.Meta.Raw.TryGetValue("norm_version", out var v) ? v : "1";
        var useFts = module.HasEmbeddedFts && normVersion == SearchQuery.NormVersion;
        if (!useFts || HasGlob(terms))
        {
            return Scan(module, terms, limit);
        }
        var ftsQuery = SearchQuery.FtsQuery(terms);
        var hits = new List<FtsHit>();
        using var command = module.CreateQuery(
            "SELECT CAST(book AS BLOB), chapter, verse, snippet(fts, 3, '[', ']', '\u2026', 8) " +
            "FROM fts WHERE fts MATCH ?1 ORDER BY rank LIMIT ?2", ftsQuery, (long)limit);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            hits.Add(new FtsHit(
                ModuleReader.Utf8(reader.GetValue(0), "fts.book"),
                checked((ushort)reader.GetInt64(1)),
                checked((ushort)reader.GetInt64(2)),
                reader.GetString(3)));
        }
        return hits;
    }

    /// <summary>Scan oracle: every verse of the module in canonical order, matched in managed code.</summary>
    public static List<FtsHit> ScanOracle(ModuleReader module, string query, int limit)
    {
        var terms = SearchQuery.Parse(query);
        if (terms.Count == 0 || limit <= 0)
        {
            return new List<FtsHit>();
        }
        return Scan(module, terms, limit);
    }

    /// <summary>
    /// Notes/footnotes/cross-references scan (Rust search.rs search_notes): spans of kinds
    /// f/n/x in canonical order, matched in managed code with the same lexemes as verse
    /// search. Header notes (verse IS NULL) answer with verse 1 so the jump opens the chapter
    /// start. Stage 4 M2 ports the module-only scan; the external xref-layer pass of the
    /// oracle (eng→target_vrs verse conversion) is open — docs/OPEN-QUESTIONS.md.
    /// </summary>
    public static List<FtsHit> SearchNotes(ModuleReader module, string query, int limit)
    {
        var terms = SearchQuery.Parse(query);
        if (terms.Count == 0 || limit <= 0)
        {
            return new List<FtsHit>();
        }
        var hits = new List<FtsHit>();
        using var command = module.CreateQuery(
            "SELECT b.code, s.chapter, s.verse, CAST(s.text AS BLOB) " +
            "FROM spans s JOIN books b ON b.book_id = s.book_id " +
            "WHERE s.kind IN ('f','n','x') AND s.text != '' " +
            "ORDER BY b.ord, s.chapter, s.verse");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var norm = Normalize.ForSearch(TextTools.CollapseSpaces(ModuleReader.Utf8(reader.GetValue(3), "spans.text")));
            if (SearchQuery.ScanMatch(norm, terms) is { } snippet)
            {
                var verse = reader.IsDBNull(2) ? (ushort)1 : Math.Max((ushort)1, checked((ushort)reader.GetInt64(2)));
                hits.Add(new FtsHit(reader.GetString(0), checked((ushort)reader.GetInt64(1)), verse, snippet));
                if (hits.Count >= limit)
                {
                    return hits;
                }
            }
        }
        return hits;
    }

    /// <summary>Exact scan match behind a conservative UTF-8 prefilter: uncommon or
    /// invalid bytes always take the strict decode/normalize path; a negative answer is
    /// emitted only for one-to-one ASCII/Cyrillic text where the required literal is absent.</summary>
    private static string? ScanSnippet(object? value, List<SearchTerm> terms, string?[] needles)
    {
        if (value is byte[] bytes && !CouldMatchSimpleUtf8(bytes, needles))
        {
            return null;
        }
        var norm = Normalize.ForSearch(TextTools.CollapseSpaces(ModuleReader.Utf8(value, "verses.text")));
        return SearchQuery.ScanMatch(norm, terms);
    }

    private static string?[] PrefilterNeedles(List<SearchTerm> terms)
    {
        var needles = new string?[terms.Count];
        for (var i = 0; i < terms.Count; i++)
        {
            var term = terms[i];
            string literal;
            if (term.Kind == SearchTermKind.Word || term.Kind == SearchTermKind.Prefix)
            {
                literal = term.Value;
            }
            else if (term.Kind == SearchTermKind.Phrase)
            {
                literal = LongestRun(term.Value.Split(' '));
            }
            else
            {
                literal = LongestRun(term.Value);
            }
            needles[i] = literal.Length > 0 && IsSimpleNeedle(literal) ? literal : null;
        }
        return needles;
    }

    private static string LongestRun(string[] parts)
    {
        var best = string.Empty;
        foreach (var part in parts)
        {
            if (part.Length > best.Length)
            {
                best = part;
            }
        }
        return best;
    }

    private static string LongestRun(string pattern)
    {
        var best = string.Empty;
        var start = -1;
        for (var i = 0; i <= pattern.Length; i++)
        {
            var literal = i < pattern.Length && pattern[i] != '*' && pattern[i] != '?';
            if (literal && start < 0)
            {
                start = i;
            }
            if ((!literal || i == pattern.Length) && start >= 0)
            {
                if (i - start > best.Length)
                {
                    best = pattern.Substring(start, i - start);
                }
                start = -1;
            }
        }
        return best;
    }

    private static bool IsSimpleNeedle(string s)
    {
        foreach (var c in s)
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9' or >= '\u0430' and <= '\u044F' or 'ё')
              {
                  continue;
            }
              return false;
        }
          return true;
    }

    private static bool CouldMatchSimpleUtf8(ReadOnlySpan<byte> bytes, string?[] needles)
    {
        if (needles.Length > 8)
        {
            return true;
        }
        var useful = 0;
        foreach (var needle in needles)
        {
            if (needle != null)
            {
                useful++;
            }
        }
        if (useful == 0)
        {
            return true;
        }
        Span<bool> found = stackalloc bool[8];
        var pos = 0;
        while (pos < bytes.Length)
        {
            if (!TryDecodeSimpleUtf8(bytes, pos, out var first, out var width))
            {
                return true; // exact validation/normalization owns invalid or uncommon text
            }
            for (var i = 0; i < needles.Length; i++)
            {
                var needle = needles[i];
                if (needle != null && !found[i] && first == needle[0] && MatchSimpleAt(bytes, pos, needle))
                {
                    found[i] = true;
                }
            }
            pos += width;
        }
        for (var i = 0; i < needles.Length; i++)
        {
            if (needles[i] != null && !found[i])
            {
                return false;
            }
        }
        return true;
    }

    private static bool MatchSimpleAt(ReadOnlySpan<byte> bytes, int pos, string needle)
    {
        var at = pos;
        var n = 0;
        while (n < needle.Length && at < bytes.Length)
        {
            if (!TryDecodeSimpleUtf8(bytes, at, out var c, out var width) || c != needle[n])
            {
                return false;
            }
            at += width;
            n++;
        }
        return n == needle.Length;
    }

    private static bool TryDecodeSimpleUtf8(ReadOnlySpan<byte> bytes, int pos, out char normalized, out int width)
    {
        normalized = '\0';
        width = 0;
        if (System.Text.Rune.DecodeFromUtf8(bytes[pos..], out var rune, out var consumed) != System.Buffers.OperationStatus.Done ||
            rune.Value > char.MaxValue)
        {
            return false;
        }
        width = consumed;
        return TryNormalizeSimple((char)rune.Value, out normalized);
    }

    private static bool TryNormalizeSimple(char c, out char normalized)
    {
        if (c < 0x80)
        {
            normalized = c is >= 'A' and <= 'Z' ? (char)(c | 0x20) : c;
            return true;
        }
        if (c is >= '\u0410' and <= '\u042F')
        {
            normalized = (char)(c + 0x20);
            return true;
        }
        if (c is >= '\u0430' and <= '\u044F')
        {
            normalized = c;
            return true;
        }
        switch (c)
        {
            case 'Ё':
            case 'ё':
            case 'ѣ':
            case 'Ѣ':
                normalized = 'е';
                return true;
            case 'і':
            case 'І':
            case 'ѵ':
            case 'Ѵ':
                normalized = 'и';
                return true;
            case 'ѳ':
            case 'Ѳ':
                normalized = 'ф';
                return true;
            case '\u00AB':
            case '\u00BB':
            case '\u2013':
            case '\u2014':
            case '\u2018':
            case '\u2019':
            case '\u201C':
            case '\u201D':
            case '\u2026':
                normalized = c;
                return true;
            default:
                normalized = '\0';
                return false;
        }
    }

    private static bool HasGlob(List<SearchTerm> terms)
    {
        foreach (var t in terms)
        {
            if (t.Kind == SearchTermKind.Glob)
            {
                return true;
            }
        }
        return false;
    }

    private static List<FtsHit> Scan(ModuleReader module, List<SearchTerm> terms, int limit)
    {
        var hits = new List<FtsHit>();
        var needles = PrefilterNeedles(terms);
        var bookIdsInCanonicalOrder = true;
        for (var i = 1; i < module.Books.Count; i++)
        {
            if (module.Books[i].BookId <= module.Books[i - 1].BookId ||
                module.Books[i].Order <= module.Books[i - 1].Order)
            {
                bookIdsInCanonicalOrder = false;
                break;
            }
        }
        if (bookIdsInCanonicalOrder)
        {
            // The verses primary key already walks the module in canonical order when
            // ord is strictly increasing in lockstep with book_id, so SQLite can stream
            // rows straight from the index. A join ordered by b.ord
            // forces a temp B-tree instead: even a limit-20 hit on GEN 1 first
            // materializes and sorts all 31k rows.
            var codes = new Dictionary<long, string>();
            foreach (var book in module.Books)
            {
                codes[book.BookId] = book.Code;
            }
            using var fastCommand = module.CreateQuery(
                "SELECT book_id, chapter, verse, CAST(text AS BLOB) FROM verses " +
                "ORDER BY book_id, chapter, verse");
            using var fastReader = fastCommand.ExecuteReader();
            while (fastReader.Read())
            {
                if (!codes.TryGetValue(fastReader.GetInt64(0), out var code))
                {
                    continue; // the join form drops orphan verse rows
                }
                var snippet = ScanSnippet(fastReader.GetValue(3), terms, needles);
                if (snippet == null)
                {
                    continue;
                }
                hits.Add(new FtsHit(
                    code,
                    checked((ushort)fastReader.GetInt64(1)),
                    checked((ushort)fastReader.GetInt64(2)),
                    snippet));
                if (hits.Count >= limit)
                {
                    return hits;
                }
            }
            return hits;
        }

        // Exotic book_id/ord layouts keep the exact relational ordering.
        using var command = module.CreateQuery(
            "SELECT CAST(b.code AS BLOB), v.chapter, v.verse, CAST(v.text AS BLOB) " +
            "FROM verses v JOIN books b ON b.book_id = v.book_id ORDER BY b.ord, v.chapter, v.verse");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var snippet = ScanSnippet(reader.GetValue(3), terms, needles);
            if (snippet != null)
            {
                hits.Add(new FtsHit(
                    ModuleReader.Utf8(reader.GetValue(0), "books.code"),
                    checked((ushort)reader.GetInt64(1)),
                    checked((ushort)reader.GetInt64(2)),
                    snippet));
                if (hits.Count >= limit)
                {
                    break;
                }
            }
        }
        return hits;
    }
}
