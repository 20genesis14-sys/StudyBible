using System;
using System.Collections.Generic;
using System.Linq;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// ReaderWorkspace (Stage 4 M9, ADR 0034/0037): parity with the Flutter oracle
/// <c>apps/studybible-flutter/lib/workspace/reader_workspace.dart</c> (class ReaderWorkspace,
/// _maxEntries = 250, go/back/forward/updateSnapshot) and the two logical panes of the
/// comparison architecture. Behaviour rules are pinned one by one with the oracle lines:
///  - the stack keeps at most 250 entries and EVICTS THE OLDEST past the bound (oracle go():
///    removeRange(0, len - _maxEntries); index = len - 1) — never refuses, never drops newest;
///  - go() cuts the forward tail, a duplicate of the current position is no transition but
///    refreshes the pane snapshot (oracle go() first branch + samePlace);
///  - back()/forward() only move the cursor and return null at the ends;
///  - both pane positions survive split toggles, pane switches and link changes (ADR 0034);
///  - the stored document keeps the stack, cursor, panes and split state, and a corrupt or
///    empty document starts an empty workspace (oracle load(): «битая запись — пустой стек»).
/// </summary>
public class ReaderWorkspaceTests
{
    private static WorkspaceLocation Loc(string book, int chapter, int verse = 0, string module = "rso") =>
        WorkspaceLocation.OfVerse(module, book, chapter, verse);

    // The pane snapshot is an open dictionary, so record equality compares it by reference;
    // location equality in the oracle is samePlace (kind/module/book/chapter/verse/screen),
    // which is what the assertions below mean by "the same place".
    private static void AssertSamePlace(WorkspaceLocation? expected, WorkspaceLocation? actual)
    {
        Assert.NotNull(actual);
        Assert.True(expected!.SamePlace(actual!), expected + " != " + actual);
    }

    [Fact]
    public void Go_writes_a_transition_and_dedupes_the_current_place()
    {
        var workspace = new ReaderWorkspace();
        Assert.Null(workspace.Current);
        Assert.False(workspace.CanBack);
        Assert.False(workspace.CanForward);

        workspace.Go(Loc("GEN", 1, 1));
        workspace.Go(Loc("GEN", 2, 1));
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(1, workspace.Index);
        AssertSamePlace(Loc("GEN", 2, 1), workspace.Current);
        Assert.True(workspace.CanBack);
        Assert.False(workspace.CanForward);

        // Oracle go(): current?.samePlace(loc) == true — the same place is not a transition.
        workspace.Go(Loc("GEN", 2, 1));
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(1, workspace.Index);

        // ...but the pane snapshot of the current entry is refreshed.
        var refreshed = Loc("GEN", 2, 1).WithPane(new Dictionary<string, string> { ["split"] = "true" });
        workspace.Go(refreshed);
        Assert.Equal(2, workspace.Depth);
        Assert.Equal("true", workspace.Current!.Pane["split"]);
    }

    [Fact]
    public void Go_cuts_the_forward_tail_after_back()
    {
        var workspace = new ReaderWorkspace();
        workspace.Go(Loc("GEN", 1));
        workspace.Go(Loc("GEN", 2));
        workspace.Go(Loc("GEN", 3));
        AssertSamePlace(Loc("GEN", 2), workspace.Back());
        Assert.True(workspace.CanForward);
        workspace.Go(Loc("EXO", 1));
        Assert.False(workspace.CanForward);
        Assert.Equal(3, workspace.Depth);
        AssertSamePlace(Loc("EXO", 1), workspace.Current);
    }

    [Fact]
    public void Back_and_forward_walk_the_cursor_and_stop_at_the_ends()
    {
        var workspace = new ReaderWorkspace();
        workspace.Go(Loc("GEN", 1));
        workspace.Go(Loc("GEN", 2));
        workspace.Go(Loc("GEN", 3));
        AssertSamePlace(Loc("GEN", 2), workspace.Back());
        AssertSamePlace(Loc("GEN", 1), workspace.Back());
        Assert.Null(workspace.Back());
        AssertSamePlace(Loc("GEN", 1), workspace.Current);
        AssertSamePlace(Loc("GEN", 2), workspace.Forward());
        AssertSamePlace(Loc("GEN", 3), workspace.Forward());
        Assert.Null(workspace.Forward());
        Assert.Equal(3, workspace.Depth);
        Assert.Equal(2, workspace.Index);
    }

    [Fact]
    public void Stack_is_bounded_to_250_and_evicts_the_oldest_entries()
    {
        var workspace = new ReaderWorkspace();
        for (int i = 1; i <= ReaderWorkspace.MaxEntries; i++)
        {
            workspace.Go(Loc("GEN", i));
        }
        Assert.Equal(250, workspace.Depth);
        AssertSamePlace(Loc("GEN", 249), workspace.Back());
        workspace.Forward();

        // 251st transition: the OLDEST entry leaves, the cursor lands on the newest (oracle
        // removeRange(0, len - 250) + index = len - 1).
        workspace.Go(Loc("EXO", 1));
        Assert.Equal(250, workspace.Depth);
        Assert.Equal(249, workspace.Index);
        AssertSamePlace(Loc("EXO", 1), workspace.Current);
        var oldest = workspace.Back();
        for (int i = 0; i < 248; i++)
        {
            oldest = workspace.Back();
        }
        AssertSamePlace(Loc("GEN", 2), oldest);
        Assert.Null(workspace.Back());
    }

    [Fact]
    public void Overflow_of_a_long_run_keeps_the_newest_250_in_order()
    {
        var workspace = new ReaderWorkspace();
        for (int i = 1; i <= 400; i++)
        {
            workspace.Go(Loc("GEN", i));
        }
        Assert.Equal(250, workspace.Depth);
        AssertSamePlace(Loc("GEN", 400), workspace.Current);
        var walked = new List<int>();
        while (workspace.CanBack)
        {
            walked.Add(workspace.Back()!.Chapter);
        }
        walked.Reverse();
        // The current entry (400) is the cursor, back walks the 249 entries behind it.
        Assert.Equal(Enumerable.Range(151, 249).ToList(), walked);
    }

    [Fact]
    public void UpdateSnapshot_rewrites_the_current_entry_without_a_transition()
    {
        var workspace = new ReaderWorkspace();
        workspace.UpdateSnapshot(new Dictionary<string, string> { ["x"] = "1" });
        Assert.Null(workspace.Current);
        workspace.Go(Loc("GEN", 1));
        workspace.UpdateSnapshot(new Dictionary<string, string> { ["ratio"] = "0.6" });
        Assert.Equal(1, workspace.Depth);
        Assert.Equal("0.6", workspace.Current!.Pane["ratio"]);
    }

    [Fact]
    public void Both_pane_positions_survive_split_and_link_changes()
    {
        var workspace = new ReaderWorkspace();
        workspace.SetPanePosition(0, "rso", "GEN", 1, 5);
        workspace.SetPanePosition(1, "engwebp", "PSA", 23, 1);
        workspace.SetSplit(true);
        workspace.SetActivePane(1);
        workspace.SetSplitRatio(0.7);
        workspace.SetPaneLinkGroup(1, string.Empty);
        Assert.False(workspace.Linked);
        workspace.SetSplit(false);
        workspace.SetActivePane(0);
        workspace.SetSplit(true);
        Assert.Equal("rso", workspace.Panes[0].Module);
        Assert.Equal(5, workspace.Panes[0].Verse);
        Assert.Equal("engwebp", workspace.Panes[1].Module);
        Assert.Equal("PSA", workspace.Panes[1].Book);
        Assert.Equal(23, workspace.Panes[1].Chapter);
        Assert.Equal(1, workspace.Panes[1].Verse);
        Assert.Equal(0.7, workspace.SplitRatio, 3);
        Assert.Equal(0, workspace.ActivePane);
    }

    [Fact]
    public void Linked_needs_both_panes_in_one_non_empty_group()
    {
        var workspace = new ReaderWorkspace();
        Assert.True(workspace.Linked);
        workspace.SetPaneLinkGroup(1, string.Empty);
        Assert.False(workspace.Linked);
        workspace.SetPaneLinkGroup(0, "other");
        workspace.SetPaneLinkGroup(1, "main");
        Assert.False(workspace.Linked);
        workspace.SetPaneLinkGroup(0, "main");
        Assert.True(workspace.Linked);
    }

    [Fact]
    public void Split_ratio_clamps_to_quarter_three_quarters()
    {
        var workspace = new ReaderWorkspace();
        workspace.SetSplitRatio(0.1);
        Assert.Equal(0.25, workspace.SplitRatio, 3);
        workspace.SetSplitRatio(0.99);
        Assert.Equal(0.75, workspace.SplitRatio, 3);
        workspace.SetSplitRatio(0.5);
        Assert.Equal(0.5, workspace.SplitRatio, 3);
    }

    [Fact]
    public void Document_round_trips_stack_cursor_panes_and_split()
    {
        var workspace = new ReaderWorkspace();
        workspace.Go(Loc("GEN", 1, 1));
        workspace.Go(Loc("GEN", 2, 3).WithPane(new Dictionary<string, string> { ["split"] = "true" }));
        workspace.Back();
        workspace.SetPanePosition(0, "rso", "GEN", 1, 1);
        workspace.SetPanePosition(1, "engwebp", "GEN", 2, 3);
        workspace.SetPaneLinkGroup(1, string.Empty);
        workspace.SetSplit(true);
        workspace.SetSplitRatio(0.4);
        workspace.SetActivePane(1);

        var restored = ReaderWorkspace.Deserialize(workspace.Serialize());
        Assert.Equal(workspace.Depth, restored.Depth);
        Assert.Equal(workspace.Index, restored.Index);
        AssertSamePlace(workspace.Current, restored.Current);
        Assert.Equal(workspace.Split, restored.Split);
        Assert.Equal(workspace.SplitRatio, restored.SplitRatio, 3);
        Assert.Equal(workspace.ActivePane, restored.ActivePane);
        Assert.Equal(workspace.Panes[0], restored.Panes[0]);
        Assert.Equal(workspace.Panes[1], restored.Panes[1]);
    }

    [Fact]
    public void Corrupt_empty_or_broken_document_starts_an_empty_workspace()
    {
        foreach (string? json in new[] { null, string.Empty, "{", "[]", "{\"index\":5,\"stack\":[{\"module\":\"\"}]}", "{}" })
        {
            var workspace = ReaderWorkspace.Deserialize(json);
            Assert.Equal(0, workspace.Depth);
            Assert.Equal(-1, workspace.Index);
            Assert.Null(workspace.Current);
        }
        var extra = ReaderWorkspace.Deserialize("{\"v\":1,\"index\":99,\"stack\":[{\"module\":\"rso\",\"book\":\"GEN\",\"ch\":1,\"v\":1}]}");
        Assert.Equal(1, extra.Depth);
        Assert.Equal(0, extra.Index);
    }

    [Fact]
    public void Stored_stack_longer_than_the_bound_keeps_the_newest_entries()
    {
        var entries = string.Join(",", Enumerable.Range(1, 300).Select(i =>
            "{\"module\":\"rso\",\"book\":\"GEN\",\"ch\":" + i + ",\"v\":1}"));
        var workspace = ReaderWorkspace.Deserialize("{\"v\":1,\"index\":299,\"stack\":[" + entries + "]}");
        Assert.Equal(250, workspace.Depth);
        AssertSamePlace(Loc("GEN", 300, 1), workspace.Current);
        Assert.Equal(249, workspace.Index);
        var first = workspace.Back();
        while (workspace.CanBack)
        {
            first = workspace.Back();
        }
        AssertSamePlace(Loc("GEN", 51, 1), first);
    }

    [Fact]
    public void Pane_and_ratio_values_out_of_range_are_clamped_on_load()
    {
        var workspace = ReaderWorkspace.Deserialize(
            "{\"v\":1,\"index\":0,\"stack\":[{\"module\":\"rso\",\"book\":\"GEN\",\"ch\":1,\"v\":1}],"
            + "\"ratio\":2.0,\"active\":9,\"split\":true}");
        Assert.Equal(0.75, workspace.SplitRatio, 3);
        Assert.Equal(1, workspace.ActivePane);
        Assert.True(workspace.Split);
    }
}
