using System;
using System.Collections.Generic;
using System.Linq;

namespace StudyBible.Data;

/// <summary>
/// One occurrence of a Strong number: the module it was found in, the verse coordinates,
/// the w1 word indexes carrying the number (empty when the source cannot mark words) and the
/// normalized verse snippet with [ ] around the marked words — the row shape of the oracle
/// reverse Strong search extended with the module id for the cross-module enumeration.
/// </summary>
public sealed record StrongOccurrence(
    string ModuleId,
    string Book,
    ushort Chapter,
    ushort Verse,
    IReadOnlyList<ushort> Words,
    string Snippet);

/// <summary>
/// «All occurrences» of a Strong number (Stage 4 M4): per module the windowed reverse search
/// of <see cref="StrongLayerReader"/> — canonical (book_id, chapter, verse, word) order with
/// the exact uW/suffix fallback chain of the oracle — merged across modules in the order the
/// caller passes them (the catalog order of the installed translations). The oracle itself
/// searches inside ONE module (the current translation); the cross-module enumeration is the
/// milestone's additive extension and never reorders within a module.
/// </summary>
public static class StrongOccurrences
{
    /// <summary>Page size of the oracle reverse Strong paging (_strongPage).</summary>
    public const int Page = 500;

    /// <summary>Safety cap of the oracle reverse Strong paging (_strongFetchLimit).</summary>
    public const int FetchLimit = 30000;

    /// <summary>
    /// Occurrences inside one opened module: the windowed scan with the layer applied when it
    /// fits. Offset/limit paging matches the oracle — a window past the end is an empty list,
    /// never an error.
    /// </summary>
    public static IReadOnlyList<StrongOccurrence> InModule(
        ModuleReader module, string code, int offset, int limit, StrongLayerReader? layer = null)
    {
        var hits = StrongLayerReader.SearchStrongWindow(module, code, offset, limit, layer);
        var result = new List<StrongOccurrence>(hits.Count);
        foreach (var hit in hits)
        {
            result.Add(new StrongOccurrence(module.Meta.Id, hit.Book, hit.Chapter, hit.Verse, hit.Words, hit.Snippet));
        }
        return result;
    }

    /// <summary>
    /// Merge per-module occurrence streams into one paginated sequence: modules in the order
    /// given, occurrences inside a module in the order the module source yields them
    /// (canonical for the layer scan). The sequence is lazy — a caller taking the first page
    /// never pays for the tail of the corpus.
    /// </summary>
    public static IEnumerable<StrongOccurrence> Merge(
        IEnumerable<(string ModuleId, IEnumerable<StrongOccurrence> Hits)> modules)
    {
        foreach (var (_, hits) in modules)
        {
            foreach (var hit in hits)
            {
                yield return hit;
            }
        }
    }

    /// <summary>
    /// Lazy per-module occurrence stream with the oracle paging cap: windows of
    /// <see cref="Page"/> rows pulled until a short page or <see cref="FetchLimit"/> rows.
    /// </summary>
    public static IEnumerable<StrongOccurrence> StreamModule(
        ModuleReader module, string code, StrongLayerReader? layer = null, int cap = FetchLimit)
    {
        var offset = 0;
        while (offset < cap)
        {
            var page = InModule(module, code, offset, Math.Min(Page, cap - offset), layer);
            if (page.Count == 0)
            {
                yield break;
            }
            foreach (var hit in page)
            {
                yield return hit;
            }
            if (page.Count < Page)
            {
                yield break;
            }
            offset += page.Count;
        }
    }
}
