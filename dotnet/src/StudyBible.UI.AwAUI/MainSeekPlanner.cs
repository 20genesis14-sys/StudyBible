using System;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Jump math of the reading-feed verse seek (ADR 0037, oracle
/// <c>apps/studybible-flutter/lib/reader/reader_controller.dart</c> _seekVerseChapter). Since
/// AwAUI 0.3.11 the virtualized feed exposes its row offsets (ItemsRepeater.GetOffsetForIndex),
/// so the iterate-and-estimate port is gone: one API jump puts the verse on the reading line,
/// the realized-row correction settles the estimate error. Pure math lives here so the jump
/// sizes are pinned by tests; the UI loop is ReadingScreen.MainSeekStep.
/// </summary>
public static class MainSeekPlanner
{
    /// <summary>
    /// Attempt cap of one seek before the verse is in the zone. The API jump lands in 1–2
    /// steps, so the cap only guards the layout lag of a cold load (rows or the viewport not
    /// ready yet): every such tick is a retry, and the cap is the give-up. Settle ticks after
    /// the zone is reached do not count against it — they have their own cap.
    /// </summary>
    public const int AttemptCap = 16;

    /// <summary>
    /// Ticks of the settle phase: the verse is already in the zone and the seek only waits
    /// for the feed height to stop moving before recording the restored verse (plus any last
    /// correction). Separate from the attempt budget, so reaching the zone at the AttemptCap
    /// edge still finalizes with the target verse instead of giving up and writing the top row.
    /// </summary>
    public const int SettleCap = 16;

    /// <summary>Cap of the realized-row corrections: an estimate that missed by more than two
    /// corrections leaves the verse on screen off the exact reading line rather than looping.</summary>
    public const int CorrectionCap = 2;

    /// <summary>Cap of the API jumps toward an unrealized verse: measured rows refine the
    /// estimate every frame, so a re-jump converges — the cap only stops a pathological feed.</summary>
    public const int JumpCap = 6;

    /// <summary>Top edge of the oracle comfort zone: a verse inside it is not scrolled at all.</summary>
    public const double ComfortTopFraction = 0.10;

    /// <summary>Bottom edge of the oracle comfort zone (60 % of the viewport).</summary>
    public const double ComfortBottomFraction = 0.60;

    /// <summary>Reading line of the oracle: a verse outside the zone is scrolled here (15 %).</summary>
    public const double ReadingLineFraction = 0.15;

    /// <summary>
    /// Correction of one realized seek step (oracle _seekVerseChapter lines 553–570): the verse
    /// row sits <paramref name="rowY"/> pixels below the viewport top. Inside the comfort zone
    /// (10–60 % of the viewport height) the feed does not move at all and the result is null —
    /// this is what keeps a chapter opened at verse 1 exactly where it always was, heading and
    /// all. Outside the zone the target puts the row on the reading line (15 %), clamped into
    /// the scroll range.
    /// </summary>
    public static double? CorrectionTarget(double offsetY, double rowY, double viewportHeight, double maxOffsetY)
    {
        if (viewportHeight <= 0)
        {
            return null;
        }
        if (rowY >= viewportHeight * ComfortTopFraction && rowY <= viewportHeight * ComfortBottomFraction)
        {
            return null;
        }
        double max = Math.Max(0, maxOffsetY);
        return Math.Clamp(offsetY + rowY - viewportHeight * ReadingLineFraction, 0, max);
    }

    /// <summary>
    /// Scroll offset that puts a row starting at <paramref name="rowStartOffset"/> on the
    /// reading line: the row top rests 15 % of the viewport below the top edge. The input is
    /// the ItemsRepeater.GetOffsetForIndex(ScrollAlignment.Start) answer — measured rows exact,
    /// unmeasured rows estimated — clamped into the scroll range.
    /// </summary>
    public static double ReadingLineTarget(double rowStartOffset, double viewportHeight, double maxOffsetY)
    {
        double max = Math.Max(0, maxOffsetY);
        if (viewportHeight <= 0)
        {
            return Math.Clamp(rowStartOffset, 0, max);
        }
        return Math.Clamp(rowStartOffset - viewportHeight * ReadingLineFraction, 0, max);
    }
}
