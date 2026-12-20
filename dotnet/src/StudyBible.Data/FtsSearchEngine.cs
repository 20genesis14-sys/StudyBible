using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>
/// FTS5-backed ISearchEngine adapter (ADR 0046). Deliberately thin: parsing,
/// stale-index fallback, glob scan fallback, ordering and error propagation stay
/// in the proven FtsSearch execution path.
/// </summary>
public sealed class FtsSearchEngine : ISearchEngine
{
    private readonly ModuleReader _module;

    public FtsSearchEngine(ModuleReader module)
    {
        _module = module ?? throw new ArgumentNullException(nameof(module));
    }

    public IReadOnlyList<SearchHit> Search(string query, int limit)
    {
        var hits = FtsSearch.Search(_module, query, limit);
        var result = new List<SearchHit>(hits.Count);
        foreach (var hit in hits)
        {
            result.Add(new SearchHit(hit.Book, hit.Chapter, hit.Verse, hit.Snippet));
        }
        return result;
    }
}
