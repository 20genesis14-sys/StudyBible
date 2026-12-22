using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>Verse coordinate of the pane synchronization: book + chapter + verse.</summary>
public readonly record struct PaneVerse(string Book, int Chapter, int Verse)
{
    public override string ToString() => Book + " " + Chapter + ":" + Verse;
}

/// <summary>Result kind of a mapped visible-verse lookup (ADR 0034: explicit range/no-match state).</summary>
public enum PaneSyncMatch
{
    /// <summary>The verse maps: the target coordinate is set (same number when the modules share a versification).</summary>
    Mapped,

    /// <summary>The versifications have no correspondence for the verse — the explicit no-match state.</summary>
    NoMatch,
}

/// <summary>Outcome of mapping one visible verse into the versification of the other pane.</summary>
public readonly record struct PaneSyncTarget(PaneSyncMatch Match, PaneVerse Target)
{
    public static PaneSyncTarget Of(PaneVerse verse) => new(PaneSyncMatch.Mapped, verse);
    public static PaneSyncTarget None { get; } = new(PaneSyncMatch.NoMatch, default);
}

/// <summary>
/// Versification-mapped verse lookup between two panes (ADR 0034 «mapped visible-verse
/// synchronization», oracle <c>_mapScrollVerse</c>/<c>_mapBetween</c>): the same module maps
/// identity, equal versifications take the short path of the same number, otherwise the
/// conversion goes through org with the curated verse map. Results cache in a 256-entry
/// map that clears whole when full — the oracle eviction policy, kept exactly.
/// </summary>
public sealed class PaneVerseMapper
{
    /// <summary>Cache bound of the oracle (_scrollMappings clears at 256).</summary>
    public const int CacheBound = 256;

    private readonly Dictionary<(string From, string To, string Book, int Chapter, int Verse), PaneVerse> _cache = new();
    private readonly Func<string, Versification?> _versificationOf;

    /// <param name="versificationOf">Versification of one module id, null when unknown — a null yields NoMatch.</param>
    public PaneVerseMapper(Func<string, Versification?> versificationOf)
    {
        _versificationOf = versificationOf ?? throw new ArgumentNullException(nameof(versificationOf));
    }

    /// <summary>Cached pairs so far (test/diagnostic accounting, oracle cache size pin).</summary>
    public int CachedCount => _cache.Count;

    /// <summary>
    /// [book] [chapter]:[verse] of the source module in the target module; NoMatch when the
    /// versifications have no correspondence or one side is unknown (oracle: null of
    /// <c>_mapBetween</c>/<c>_convFromPane</c>).
    /// </summary>
    public PaneSyncTarget Map(string sourceModule, string targetModule, string book, int chapter, int verse)
    {
        // Oracle _mapBetween: the same module returns the verse unchanged, no conversion.
        if (string.Equals(sourceModule, targetModule, StringComparison.Ordinal))
        {
            return PaneSyncTarget.Of(new PaneVerse(book, chapter, verse));
        }
        var key = (sourceModule, targetModule, book, chapter, verse);
        if (_cache.TryGetValue(key, out var cached))
        {
            return PaneSyncTarget.Of(cached);
        }
        var result = MapUncached(sourceModule, targetModule, book, chapter, verse);
        if (result.Match == PaneSyncMatch.Mapped)
        {
            if (_cache.Count >= CacheBound)
            {
                _cache.Clear();
            }
            _cache[key] = result.Target;
        }
        return result;
    }

    private PaneSyncTarget MapUncached(string sourceModule, string targetModule, string book, int chapter, int verse)
    {
        var from = _versificationOf(sourceModule);
        var to = _versificationOf(targetModule);
        if (from is null || to is null || !BookCode.TryCreate(book, out var code))
        {
            return PaneSyncTarget.None;
        }
        // Oracle short path: equal versifications use the same number without conversion.
        if (string.Equals(from.Name, to.Name, StringComparison.Ordinal))
        {
            return PaneSyncTarget.Of(new PaneVerse(book, chapter, verse));
        }
        var converted = from.Convert(to, new VerseKey(code, checked((ushort)chapter), checked((ushort)verse)));
        if (converted.Count == 0)
        {
            return PaneSyncTarget.None;
        }
        var first = converted[0].WholeVerse();
        return PaneSyncTarget.Of(new PaneVerse(first.Book.AsString(), first.Chapter, first.Verse));
    }
}

/// <summary>
/// Latest-request validation of the pane synchronization (ADR 0034): the oracle
/// <c>_syncGen</c> generation — a result that awaited may only apply while its generation
/// is still the newest. Every new sync request or explicit invalidation bumps the
/// generation; a stale generation is dropped by the caller.
/// </summary>
public sealed class PaneSyncGate
{
    private int _generation;

    /// <summary>Current generation; a captured request is valid while the generation stands.</summary>
    public int Generation => _generation;

    /// <summary>Open a new sync request: returns its generation token and invalidates older ones.</summary>
    public int Begin() => ++_generation;

    /// <summary>Drop every pending request (navigation, unlink, pane close — oracle _syncGen++).</summary>
    public void Invalidate() => _generation++;

    /// <summary>The request of [token] may still apply: nothing newer arrived.</summary>
    public bool Valid(int token) => token == _generation;
}

/// <summary>
/// Scroll-follow decision of the linked-pane synchronization (ADR 0034, oracle
/// <c>_followVisible</c> at the verse level): given the anchor verse the active pane shows
/// and the position of the follower pane, decide where the follower must go. The follower
/// does not move when it already shows the mapped verse in range; a chapter change of the
/// target or a verse outside the visible range produces an explicit follow request, and an
/// unmappable verse the explicit no-match state — never a percentage, never a silent jump.
/// </summary>
public static class PaneSync
{
    /// <summary>What the follower pane does with a mapped anchor.</summary>
    public enum FollowAction
    {
        /// <summary>Already in place: the mapped verse is the follower's current position.</summary>
        Hold,

        /// <summary>Move the follower to the target verse (scroll or chapter change).</summary>
        Follow,

        /// <summary>No correspondence in the other translation — the explicit no-match state.</summary>
        NoMatch,
    }

    public readonly record struct FollowDecision(FollowAction Action, PaneVerse Target)
    {
        public static FollowDecision Keep() => new(FollowAction.Hold, default);
        public static FollowDecision Go(PaneVerse target) => new(FollowAction.Follow, target);
        public static FollowDecision Missing() => new(FollowAction.NoMatch, default);
    }

    /// <summary>
    /// Decide the follower move for the anchor [book, chapter, verse] of the source pane.
    /// [followerBook]/[followerChapter]/[followerVerse] are the follower's current position.
    /// Oracle rules: a null mapping stops the follow (no-match); when the target book/chapter
    /// differs from the follower's, the follower changes its chapter; when it only differs in
    /// the verse, the follower seeks inside the chapter; matching position holds.
    /// </summary>
    public static FollowDecision Decide(
        PaneVerseMapper mapper,
        string sourceModule,
        string followerModule,
        string book,
        int chapter,
        int verse,
        string followerBook,
        int followerChapter,
        int followerVerse)
    {
        var mapped = mapper.Map(sourceModule, followerModule, book, chapter, verse);
        if (mapped.Match == PaneSyncMatch.NoMatch)
        {
            return FollowDecision.Missing();
        }
        var target = mapped.Target;
        bool samePlace = string.Equals(target.Book, followerBook, StringComparison.Ordinal)
            && target.Chapter == followerChapter
            && target.Verse == followerVerse;
        return samePlace ? FollowDecision.Keep() : FollowDecision.Go(target);
    }
}
