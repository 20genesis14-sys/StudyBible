using System;
using System.IO;
using StudyBible.AppHost;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Workspace restore of a back/forward step (Stage 4 M9, ADR 0019/0037; review round 1 F1):
/// the oracle <c>apps/studybible-flutter/lib/screens/reading_screen.dart</c> applies a step
/// through _stackBack → _applyLocation — the pane controller is mutated directly and
/// workspace.go is never called, so a step across a module boundary must not write the
/// stack. The recording switch of round 1 did: with the stack [russyn GEN 1:1, engbsb
/// GEN 5:3] a ← step appended a spurious russyn GEN 5:3 entry and the next ← returned to
/// engbsb GEN 5:3 (a loop); a → step cut the target entry itself. The restore applies the
/// target module/book/chapter/verse, mirrors the shell cells and leaves the stack and the
/// cursor exactly where the step put them.
/// </summary>
public class WorkspaceRestoreTests
{
    private static (string DataDir, string UserDataPath) NewDataRoot(params string[] modules)
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        foreach (var module in modules)
        {
            AwAuiTestData.LinkModule(modulesDir, module);
        }
        return (dataDir, Path.Combine(dataDir, "userdata.db"));
    }

    private static WorkspaceLocation Loc(string module, string book, int chapter, int verse) =>
        WorkspaceLocation.OfVerse(module, book, chapter, verse);

    // Location equality in the oracle is samePlace (kind/module/book/chapter/verse), which is
    // what the assertions below mean by "the same entry" (record equality compares the open
    // pane dictionary by reference).
    private static void AssertSamePlace(WorkspaceLocation? expected, WorkspaceLocation? actual)
    {
        Assert.NotNull(actual);
        Assert.True(expected!.SamePlace(actual!), expected + " != " + actual);
    }

    [Fact]
    public void Back_across_a_module_boundary_does_not_write_a_stack_entry()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb", "engbsb.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var workspace = new ReaderWorkspace();

        // The stack of the finding: [russyn GEN 1:1, engbsb GEN 5:3], the session standing on
        // the newest entry (recording these two transitions is the session's user path).
        workspace.Go(Loc("russyn", "GEN", 1, 1));
        workspace.Go(Loc("engbsb", "GEN", 5, 3));
        state.SelectTranslation("engbsb");
        state.OpenChapter("GEN", 5, 3);
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(1, workspace.Index);

        // ← across the boundary: the cursor moves to the russyn entry and the restore applies
        // it — the stack keeps its length and content (no spurious russyn GEN 5:3), the main
        // pane lands on the target chapter and verse and the shell cells follow.
        var target = workspace.Back();
        AssertSamePlace(Loc("russyn", "GEN", 1, 1), target);
        WorkspaceRestore.Location(state, target!);
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(0, workspace.Index);
        AssertSamePlace(target, workspace.Current);
        Assert.Equal(new ReadingPosition("russyn", "GEN", 1, 1), state.Position);
        Assert.Equal("russyn", AppSettings.Translation.Value);
        Assert.Equal("GEN", AppSettings.Book.Value);
        Assert.Equal(1, AppSettings.Chapter.Value);

        // The next ← is the end of the stack (the loop of the finding would return to
        // engbsb GEN 5:3 through the spurious entry) and → reapplies the forward entry.
        Assert.Null(workspace.Back());
        var forward = workspace.Forward();
        AssertSamePlace(Loc("engbsb", "GEN", 5, 3), forward);
        WorkspaceRestore.Location(state, forward!);
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(1, workspace.Index);
        Assert.Equal(new ReadingPosition("engbsb", "GEN", 5, 3), state.Position);
    }

    [Fact]
    public void Forward_across_a_module_boundary_does_not_write_a_stack_entry()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb", "engbsb.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var workspace = new ReaderWorkspace();

        // The same stack with the cursor on the russyn entry: a → step crosses the boundary
        // into the engbsb entry (the recording switch of round 1 cut that entry from the
        // forward tail and left the cursor on a spurious engbsb GEN 1:1).
        workspace.Go(Loc("russyn", "GEN", 1, 1));
        workspace.Go(Loc("engbsb", "GEN", 5, 3));
        workspace.Back();
        state.SelectTranslation("russyn");
        state.OpenChapter("GEN", 1, 1);
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(0, workspace.Index);

        var target = workspace.Forward();
        AssertSamePlace(Loc("engbsb", "GEN", 5, 3), target);
        WorkspaceRestore.Location(state, target!);
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(1, workspace.Index);
        AssertSamePlace(target, workspace.Current);
        Assert.Equal(new ReadingPosition("engbsb", "GEN", 5, 3), state.Position);
        Assert.Equal("engbsb", AppSettings.Translation.Value);
        Assert.Equal("GEN", AppSettings.Book.Value);
        Assert.Equal(5, AppSettings.Chapter.Value);

        // → was the end of the stack (the recording switch of round 1 would have left a
        // spurious entry ahead) and the next ← returns to the russyn entry with its own
        // place — no spurious engbsb GEN 1:1 in between.
        Assert.Null(workspace.Forward());
        var back = workspace.Back();
        AssertSamePlace(Loc("russyn", "GEN", 1, 1), back);
        WorkspaceRestore.Location(state, back!);
        Assert.Equal(2, workspace.Depth);
        Assert.Equal(0, workspace.Index);
        Assert.Equal(new ReadingPosition("russyn", "GEN", 1, 1), state.Position);
    }

    [Fact]
    public void The_screen_applies_a_stack_entry_through_the_non_recording_restore()
    {
        // Review round 1 F1: the restore called the recording ReaderSession.SelectTranslation,
        // which appended a spurious stack entry on every back/forward across a module boundary
        // and looped the next step. The call must stay on the non-recording glue.
        string screen = File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        string handler = MethodBody(screen, "private void NavigateWorkspaceLocation(WorkspaceLocation location)");
        Assert.Contains("WorkspaceRestore.Location(ReaderSession.State, location)", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("ReaderSession.SelectTranslation(", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("ReaderSession.OpenChapter(", handler, StringComparison.Ordinal);
    }

    private static string MethodBody(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "missing method: " + signature);
        int end = source.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        if (end < 0)
        {
            end = source.Length;
        }
        return source.Substring(start, end - start);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root not found above " + AppContext.BaseDirectory);
    }
}
