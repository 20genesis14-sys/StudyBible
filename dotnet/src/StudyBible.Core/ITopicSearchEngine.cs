using System.Collections.Generic;

namespace StudyBible.Core;

/// <summary>One verse hit of a topical (semantic) search, translation coordinates with the verse text as snippet.</summary>
public sealed record TopicSearchHit(string Book, ushort Chapter, ushort Verse, string Snippet, float Score);

/// <summary>
/// Narrow topical-search boundary in the spirit of <see cref="ISearchEngine"/> (ADR 0044):
/// implementations are bound to one open translation module and resolve the semantic-vec
/// index beside it. FTS execution and ranking stay in StudyBible.Data.
/// </summary>
public interface ITopicSearchEngine
{
    /// <summary>Search verses about the query topic; a missing index or an empty query yields no hits. The limit is clamped into 1..500 exactly like the oracle (limit 0 searches with 1, semantic.rs:1217).</summary>
    IReadOnlyList<TopicSearchHit> Search(string query, int limit);
}
