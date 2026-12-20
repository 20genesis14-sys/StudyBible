using System.Collections.Generic;

namespace StudyBible.Core;

/// <summary>One verse hit of a lexical module search.</summary>
public sealed record SearchHit(string Book, ushort Chapter, ushort Verse, string Snippet);

/// <summary>
/// Narrow lexical-search boundary (ADR 0046). Implementations are module-bound:
/// the composition root creates one engine for a live module, and the engine does
/// not outlive that module. FTS execution stays in StudyBible.Data.
/// </summary>
public interface ISearchEngine
{
    /// <summary>Search the bound module; empty query or non-positive limit yield no hits.</summary>
    IReadOnlyList<SearchHit> Search(string query, int limit);
}
