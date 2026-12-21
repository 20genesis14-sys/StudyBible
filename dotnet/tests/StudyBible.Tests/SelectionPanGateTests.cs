using System;
using System.IO;
using AwAUI.Platform;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Pan / text-selection gate of Stage 3 M5 (owner decision D-1, open question 89): AwAUI 0.2.26
/// selects text with a mouse or a pen only, and its Selection.PointerDown runs before the
/// gesture arena, so a horizontal desktop drag across verse text would select and swipe the
/// chapter at the same time. The gate drops the swipe for that one case and keeps it everywhere
/// else — touch on verse text (Android has no selection), and any pointer that starts on the
/// margins, the verse numbers or the chapter heading.
/// </summary>
public class SelectionPanGateTests
{
    [Theory]
    [InlineData(PointerType.Mouse, true, true)]
    [InlineData(PointerType.Pen, true, true)]
    [InlineData(PointerType.Mouse, false, false)]
    [InlineData(PointerType.Pen, false, false)]
    [InlineData(PointerType.Touch, true, false)]
    [InlineData(PointerType.Touch, false, false)]
    public void Only_a_mouse_or_pen_drag_that_starts_on_verse_text_drops_the_swipe(
        PointerType pointerType, bool onVerseText, bool suppressed)
    {
        Assert.Equal(suppressed, SelectionPanGate.SuppressesSwipe(pointerType, onVerseText));
    }

    [Fact]
    public void Without_a_selection_on_screen_the_swipe_keeps_the_verse_text()
    {
        // Reading mode: no selection there, so a mouse drag over the verse text is the M4 swipe.
        foreach (var pointerType in new[] { PointerType.Mouse, PointerType.Pen, PointerType.Touch })
        {
            Assert.False(SelectionPanGate.SuppressesSwipe(pointerType, true, false));
            Assert.False(SelectionPanGate.SuppressesSwipe(pointerType, false, false));
        }
        Assert.True(SelectionPanGate.SuppressesSwipe(PointerType.Mouse, true));
    }

    [Fact]
    public void Every_pointer_keeps_the_swipe_outside_verse_text()
    {
        foreach (var pointerType in new[] { PointerType.Mouse, PointerType.Pen, PointerType.Touch })
        {
            Assert.False(SelectionPanGate.SuppressesSwipe(pointerType, false));
        }
    }

    [Fact]
    public void The_hit_walk_stops_at_the_swipe_panel()
    {
        // A text node inside a verse text element, the usual desktop case: the swipe yields.
        Assert.True(SelectionHitTest.IsVerseTextChain(new[]
        {
            string.Empty, "sb-verse-text", "sb-verse study", "sb-line", "sb-verses", "sb-swipe",
        }));

        // The verse number column, the row padding and the chapter heading keep the swipe.
        Assert.False(SelectionHitTest.IsVerseTextChain(new[]
        {
            "sb-verse-num", "sb-verse study", "sb-line", "sb-verses", "sb-swipe",
        }));
        Assert.False(SelectionHitTest.IsVerseTextChain(new[]
        {
            "sb-line narrow", "sb-verses", "sb-swipe",
        }));
        Assert.False(SelectionHitTest.IsVerseTextChain(new[]
        {
            "sb-reading-chapter", "sb-reading-heading", "sb-line", "sb-swath", "sb-swipe",
        }));

        Assert.False(SelectionHitTest.IsVerseTextChain(Array.Empty<string>()));
        Assert.False(SelectionHitTest.IsVerseTextChain(null!));
    }

    [Fact]
    public void The_gate_classes_are_the_ones_the_screen_sets_and_the_style_sheet_names()
    {
        // The gate walks class names; the reading screen must put those names on its nodes and
        // the style sheet must style them, so the three constants are checked against the real
        // sources of the screen instead of themselves.
        string root = RepoRoot();
        string screen = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        string css = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ShellStyles.cs"));
        foreach (string name in new[]
        {
            SelectionHitTest.VerseTextClass, SelectionHitTest.SwipePanelClass, SelectionHitTest.VerseClass,
        })
        {
            Assert.Contains("\"" + name + "\"", screen, StringComparison.Ordinal);
            Assert.Contains("." + name + " {", css, StringComparison.Ordinal);
        }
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
