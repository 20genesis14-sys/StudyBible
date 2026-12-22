using System;
using System.Collections.Generic;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// «All occurrences» service (Stage 4 M4 part 1): the reverse Strong-number search over the
/// installed translations. One module answers exactly like the oracle (the windowed scan of
/// StrongLayerReader with the «{id}-strongs» layer applied when it fits, canonical
/// book/chapter/verse order, uW and suffix fallback chain, pages of 500 under the 30000 cap);
/// the cross-module enumeration is the milestone's additive extension — modules in catalog
/// order, occurrences inside a module never reordered. Readers and resolved layers are opened
/// and closed inside each call, so a module switch or uninstall never pulls a file out from
/// under a running query.
/// </summary>
public static class StrongOccurrencesService
{
    /// <summary>Result of a paginated occurrences query: the page rows plus the has-more flag.</summary>
    public sealed record StrongOccurrencePage(IReadOnlyList<StrongOccurrence> Hits, bool HasMore);

    /// <summary>
    /// Occurrences inside one module file (oracle bridgeModuleStrongSearch parity): the layer
    /// is resolved beside the module exactly like the search screen does, the window is the
    /// oracle's offset/limit paging.
    /// </summary>
    public static StrongOccurrencePage InModule(string modulePath, string strong, int offset, int limit,
        string? cacheDirectory = null, long cacheBudget = 0)
    {
        var code = StrongDictionaryService.FirstNormalizedCode(strong);
        if (code is null)
        {
            return new StrongOccurrencePage(Array.Empty<StrongOccurrence>(), false);
        }
        using var module = ModuleReader.Open(modulePath, cacheDirectory, cacheBudget);
        using var resolved = SearchUiService.ResolveStrongsLayer(module, modulePath, cacheDirectory, cacheBudget);
        var hits = StrongOccurrences.InModule(module, code, offset, limit + 1, resolved.Layer);
        var hasMore = hits.Count > limit;
        if (hasMore)
        {
            hits = hits is List<StrongOccurrence> list ? list.GetRange(0, limit) : new List<StrongOccurrence>(hits).GetRange(0, limit);
        }
        return new StrongOccurrencePage(hits, hasMore);
    }

    /// <summary>
    /// Occurrences across every installed bible module of the catalog, in catalog order:
    /// per module the oracle single-module scan, merged without reordering. The scan stops
    /// as soon as the window plus one lookahead row is filled — a first-page query never pays
    /// for the tail of the corpus.
    /// </summary>
    public static StrongOccurrencePage InAllModules(ModuleCatalog catalog, string strong, int offset, int limit,
        string? cacheDirectory = null, long cacheBudget = 0)
    {
        var code = StrongDictionaryService.FirstNormalizedCode(strong);
        if (code is null || catalog is null)
        {
            return new StrongOccurrencePage(Array.Empty<StrongOccurrence>(), false);
        }
        var want = offset + limit + 1;
        var collected = new List<StrongOccurrence>();
        var hasMore = false;
        foreach (var entry in catalog.Modules)
        {
            if (!string.Equals(entry.Kind, ReaderShell.BibleKind, StringComparison.Ordinal) || entry.Books.Count == 0)
            {
                continue;
            }
            List<StrongOccurrence> moduleHits;
            try
            {
                using var module = ModuleReader.Open(entry.Path, cacheDirectory, cacheBudget);
                using var resolved = SearchUiService.ResolveStrongsLayer(module, entry.Path, cacheDirectory, cacheBudget);
                var remaining = want - collected.Count;
                moduleHits = new List<StrongOccurrence>(StrongOccurrences.InModule(module, code, 0, remaining, resolved.Layer));
                // A module page shorter than its own corpus tail does not matter here: the
                // merge only needs enough rows to fill the requested window plus lookahead.
            }
            catch (Exception)
            {
                // A module that fails to open is skipped like an unreadable layer candidate —
                // one corrupt file must not empty the whole answer.
                continue;
            }
            collected.AddRange(moduleHits);
            if (collected.Count >= want)
            {
                hasMore = true;
                break;
            }
        }
        var page = collected.Count <= offset
            ? new List<StrongOccurrence>()
            : collected.GetRange(offset, Math.Min(limit, collected.Count - offset));
        if (!hasMore)
        {
            // Without the early stop the lookahead row decides: more rows than offset+limit
            // were collected, or the collection itself is longer than the page end.
            hasMore = collected.Count > offset + limit;
        }
        return new StrongOccurrencePage(page, hasMore);
    }
}
