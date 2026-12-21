using System;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Geometry of the Study pane divider of the reading screen (open question 98): on a wide
/// window the pane takes a share of the reading split and the divider between the feed and the
/// pane drags that share inside the design range 0.25–0.75, the rule the Flutter app's
/// split-divider uses (apps/studybible-flutter/lib/screens/reading_screen.dart). The shell sizes
/// both children itself, so only the share is computed here. Narrow windows keep the bottom
/// sheet of its own size and never consult this.
/// </summary>
public static class StudyPaneSplit
{
    /// <summary>Width of the grab strip between the feed and the pane, in CSS px.</summary>
    public const double DividerWidth = 8;

    /// <summary>
    /// Share of the pane for a divider resting at <paramref name="dividerX"/> inside a split of
    /// width <paramref name="splitWidth"/>: the pane sits on the right, so a divider dragged to
    /// the right leaves the pane a smaller share. A split without a width yet keeps the default
    /// share instead of dividing by zero.
    /// </summary>
    public static double RatioAt(double dividerX, double splitWidth) =>
        splitWidth > 0 && !double.IsNaN(dividerX)
            ? ReaderSettings.ClampStudyPaneRatio(1 - (dividerX / splitWidth))
            : ReaderSettings.DefaultStudyPaneRatio;
}
