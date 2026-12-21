using System;
using System.Collections.Generic;
using AwAUI.Platform;
using AwAUI.UI;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Pan / text-selection gate of the reading screen (Stage 3 M5, owner decision D-1 and open
/// question 89): in AwAUI 0.2.26 <c>TextSelection.PointerDown</c> returns early on
/// <see cref="PointerType.Touch"/> (no selection on Android) and <c>Selection.PointerDown</c>
/// runs before the pointer enters the gesture arena, so one horizontal mouse drag across verse
/// text would start a selection and a chapter swipe at once. The screen therefore drops the
/// swipe for a drag that began on verse text with a mouse or a pen and keeps it for everything
/// else — touch (nothing to select there), the panel margins, the verse number column and the
/// chapter heading. The rule is pure so the four cases are pinned by tests.
/// </summary>
public static class SelectionPanGate
{
    /// <summary>
    /// True when a pan must not move the chapter: the drag started on verse text, the pointer
    /// is one AwAUI selects text with (mouse or pen, never touch), and the screen currently
    /// offers a selection there — the Study mode of Stage 3 M5. Reading mode has no selection
    /// (its text keeps user-select: none), so the swipe over verse text stays exactly as M4.
    /// </summary>
    public static bool SuppressesSwipe(PointerType pointerType, bool startedOnVerseText, bool selectionEnabled = true) =>
        selectionEnabled && startedOnVerseText && pointerType != PointerType.Touch;
}

/// <summary>
/// Element walk behind the pan gate: is the pointer-down target inside the text of a verse?
/// The reading feed wraps the text of every verse in an element carrying
/// <see cref="VerseTextClass"/>, so the walk only has to climb from the hit node (a text node
/// included) to that element and stop once it leaves the scrolling feed.
/// </summary>
public static class SelectionHitTest
{
    /// <summary>Class of the verse text node the drag selection belongs to.</summary>
    public const string VerseTextClass = "sb-verse-text";

    /// <summary>Class of the swipe panel the feed lives in: the walk stops there.</summary>
    public const string SwipePanelClass = "sb-swipe";

    /// <summary>Class of one verse row of the feed.</summary>
    public const string VerseClass = "sb-verse";

    /// <summary>Walk the hit element up to the swipe panel and tell whether it lands on verse text.</summary>
    public static bool IsVerseText(Element? target)
    {
        for (var element = target; element is not null; element = element.Parent)
        {
            if (!element.IsTextNode && element.HasClass(VerseTextClass))
            {
                return true;
            }
            if (element.HasClass(SwipePanelClass))
            {
                break;
            }
        }
        return false;
    }

    /// <summary>
    /// The same walk over the class names of the chain (the hit node first, the swipe panel
    /// last), so the rule is pinned without a mounted element tree.
    /// </summary>
    public static bool IsVerseTextChain(IEnumerable<string?> classNames)
    {
        if (classNames is null)
        {
            return false;
        }
        foreach (var name in classNames)
        {
            foreach (var part in (name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(part, VerseTextClass, StringComparison.Ordinal))
                {
                    return true;
                }
                if (string.Equals(part, SwipePanelClass, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }
        return false;
    }
}
