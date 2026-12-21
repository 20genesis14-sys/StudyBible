using System;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Geometry of the Study pane divider of the reading screen (open question 98): on a wide
/// window the pane takes a share of the reading split and the divider between the feed and the
/// pane drags that share inside the design range 0.25–0.75 — the delta rule of the Flutter app's
/// split-divider (apps/studybible-flutter/lib/screens/reading_screen.dart: the share moves by
/// the pointer travel over the split width, not to the pointer position). The shell sizes both
/// children itself, so only the share is computed here. Narrow windows keep the bottom sheet of
/// its own size and never consult this.
/// </summary>
public static class StudyPaneSplit
{
    /// <summary>
    /// Width of the grab strip between the feed and the pane, in CSS px; the style sheet sizes
    /// <c>.sb-study-divider</c> to the same value.
    /// </summary>
    public const double DividerWidth = 8;

    /// <summary>
    /// Share of the pane after a pointer that went down at <paramref name="startX"/> with the
    /// share at <paramref name="startRatio"/> moved to <paramref name="pointerX"/>, inside a split
    /// of width <paramref name="splitWidth"/>. The pane sits on the right, so a pointer that
    /// travels right leaves it a smaller share. The travel is measured from the press, so the
    /// press itself — wherever on the strip it lands — never moves the pane. A split or a pointer
    /// without a usable position keeps the share the drag started at.
    /// </summary>
    public static double DraggedRatio(double startRatio, double pointerX, double startX, double splitWidth)
    {
        double start = ReaderSettings.ClampStudyPaneRatio(startRatio);
        if (!(splitWidth > 0) || !double.IsFinite(pointerX) || !double.IsFinite(startX))
        {
            return start;
        }
        return ReaderSettings.ClampStudyPaneRatio(start - ((pointerX - startX) / splitWidth));
    }
}
