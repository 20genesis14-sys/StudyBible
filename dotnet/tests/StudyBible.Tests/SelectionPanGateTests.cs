using System;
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
    public void The_panel_classes_of_the_feed_are_the_ones_the_screen_sets()
    {
        // The gate walks class names; the screen must put the same names on the nodes.
        Assert.Equal("sb-verse-text", SelectionHitTest.VerseTextClass);
        Assert.Equal("sb-swipe", SelectionHitTest.SwipePanelClass);
        Assert.Equal("sb-verse", SelectionHitTest.VerseClass);
    }
}
