using System;
using System.Collections.Generic;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// «All occurrences» service (Stage 4 M4 part 1): the reverse Strong-number search inside
/// ONE translation, exactly like the oracle (the windowed scan of StrongLayerReader with the
/// «{id}-strongs» layer applied when it fits, canonical book/chapter/verse order, uW and
/// suffix fallback chain, pages of 500 under the 30000 cap). Owner decision 2026-12-22
/// (OQ 125): the scope is the current translation only — a cross-module «all translations»
/// enumeration comes later as a separate button and is not part of this service. Readers and
/// resolved layers are opened and closed inside each call, so a module switch or uninstall
/// never pulls a file out from under a running query.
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

}
