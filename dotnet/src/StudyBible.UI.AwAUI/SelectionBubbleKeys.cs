using AwAUI.Platform;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Keyboard rule of the selection bubble (open question 99): the bubble is a plain node of the
/// reading screen, so it takes Escape on its own. A bare Escape closes the bubble and leaves the
/// text selection on screen — only the bubble goes away; Shift+Escape and every other key are
/// left to the shell and the controls. The screen keeps the rule of when to take the key
/// (<see cref="DismissesBubble"/>), so a closed bubble never swallows Escape.
/// </summary>
public static class SelectionBubbleKeys
{
    /// <summary>True when this key press closes an open selection bubble.</summary>
    public static bool DismissesBubble(bool bubbleOpen, PhysicalKey key, KeyModifiers modifiers) =>
        bubbleOpen && key == PhysicalKey.Escape && modifiers == KeyModifiers.None;
}
