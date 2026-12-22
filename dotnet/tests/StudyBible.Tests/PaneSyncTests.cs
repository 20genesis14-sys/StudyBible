using System.Collections.Generic;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Mapped visible-verse synchronization (Stage 4 M9, ADR 0034): the oracle rules of
/// <c>apps/studybible-flutter/lib/screens/reading_screen.dart</c> — _mapBetween (same module
/// is identity, otherwise versification conversion), _followVisible (an unmappable verse is
/// the explicit no-match state, never a percentage), the 256-entry cache of _scrollMappings,
/// and the latest-request validation of _syncGen (a stale result is dropped).
/// </summary>
public class PaneSyncTests
{
    private static PaneVerseMapper Mapper() => new(name => name switch
    {
        "rsc" => Versification.Builtin("rsc"),
        "org" => Versification.Builtin("org"),
        "rso" => Versification.Builtin("rso"),
        _ => null,
    });

    [Fact]
    public void Same_module_maps_identity_even_without_versification()
    {
        var target = Mapper().Map("unknown", "unknown", "GEN", 1, 1);
        Assert.Equal(PaneSyncMatch.Mapped, target.Match);
        Assert.Equal(new PaneVerse("GEN", 1, 1), target.Target);
    }

    [Fact]
    public void Equal_versifications_take_the_same_number_short_path()
    {
        var target = Mapper().Map("rsc", "rsc", "PSA", 22, 1);
        Assert.Equal(PaneSyncMatch.Mapped, target.Match);
        Assert.Equal(new PaneVerse("PSA", 22, 1), target.Target);
    }

    [Fact]
    public void Different_versifications_convert_through_org()
    {
        var mapper = Mapper();
        // Oracle parity fixture from VersificationExtTests: rsc Ps 22:1 = org Ps 23:1.
        var forward = mapper.Map("rsc", "org", "PSA", 22, 1);
        Assert.Equal(PaneSyncMatch.Mapped, forward.Match);
        Assert.Equal(new PaneVerse("PSA", 23, 1), forward.Target);
        var back = mapper.Map("org", "rsc", "PSA", 23, 1);
        Assert.Equal(PaneSyncMatch.Mapped, back.Match);
        Assert.Equal(new PaneVerse("PSA", 22, 1), back.Target);
        // A verse without an explicit mapping keeps its number.
        Assert.Equal(new PaneVerse("GEN", 1, 1), mapper.Map("rsc", "org", "GEN", 1, 1).Target);
    }

    [Fact]
    public void Unknown_versification_or_book_is_the_explicit_no_match_state()
    {
        var mapper = Mapper();
        var unknownTarget = mapper.Map("rsc", "missing", "GEN", 1, 1);
        Assert.Equal(PaneSyncMatch.NoMatch, unknownTarget.Match);
        // A book code outside the Paratext shape cannot be resolved in a versification.
        var unmapped = mapper.Map("rsc", "org", "gen", 1, 1);
        Assert.Equal(PaneSyncMatch.NoMatch, unmapped.Match);
    }

    [Fact]
    public void Cache_clears_whole_at_256_entries_like_the_oracle()
    {
        var mapper = Mapper();
        for (int verse = 1; verse <= PaneVerseMapper.CacheBound; verse++)
        {
            Assert.Equal(PaneSyncMatch.Mapped, mapper.Map("rsc", "org", "PSA", 22, verse).Match);
        }
        Assert.Equal(PaneVerseMapper.CacheBound, mapper.CachedCount);
        Assert.Equal(PaneSyncMatch.Mapped, mapper.Map("rsc", "org", "PSA", 22, 257).Match);
        Assert.Equal(1, mapper.CachedCount);
        // A no-match result is not cached (oracle caches only a mapped CvPoint).
        mapper.Map("rsc", "missing", "GEN", 1, 1);
        Assert.Equal(1, mapper.CachedCount);
    }

    [Fact]
    public void Latest_request_wins_a_stale_generation_is_dropped()
    {
        var gate = new PaneSyncGate();
        int first = gate.Begin();
        Assert.True(gate.Valid(first));
        int second = gate.Begin();
        Assert.False(gate.Valid(first));
        Assert.True(gate.Valid(second));
        gate.Invalidate();
        Assert.False(gate.Valid(second));
        Assert.True(gate.Valid(gate.Generation));
    }

    [Fact]
    public void Decide_follows_another_chapter_and_holds_the_same_place()
    {
        var mapper = Mapper();
        var follow = PaneSync.Decide(mapper, "rsc", "org", "PSA", 22, 1, "PSA", 22, 1);
        Assert.Equal(PaneSync.FollowAction.Follow, follow.Action);
        Assert.Equal(new PaneVerse("PSA", 23, 1), follow.Target);

        var hold = PaneSync.Decide(mapper, "rsc", "org", "PSA", 22, 1, "PSA", 23, 1);
        Assert.Equal(PaneSync.FollowAction.Hold, hold.Action);

        var verseFunc = PaneSync.Decide(mapper, "rsc", "org", "GEN", 1, 1, "GEN", 1, 1);
        Assert.Equal(PaneSync.FollowAction.Hold, verseFunc.Action);

        var next = PaneSync.Decide(mapper, "rsc", "org", "GEN", 1, 2, "GEN", 1, 1);
        Assert.Equal(PaneSync.FollowAction.Follow, next.Action);
        Assert.Equal(new PaneVerse("GEN", 1, 2), next.Target);
    }

    [Fact]
    public void Decide_reports_no_match_instead_of_moving_the_follower()
    {
        var mapper = Mapper();
        var decision = PaneSync.Decide(mapper, "rsc", "missing", "GEN", 1, 2, "GEN", 1, 1);
        Assert.Equal(PaneSync.FollowAction.NoMatch, decision.Action);
        Assert.Equal(default, decision.Target);
    }

    [Fact]
    public void Same_module_follow_is_identity_across_chapters()
    {
        var mapper = Mapper();
        var decision = PaneSync.Decide(mapper, "rso", "rso", "EXO", 3, 14, "GEN", 1, 1);
        Assert.Equal(PaneSync.FollowAction.Follow, decision.Action);
        Assert.Equal(new PaneVerse("EXO", 3, 14), decision.Target);
    }
}
