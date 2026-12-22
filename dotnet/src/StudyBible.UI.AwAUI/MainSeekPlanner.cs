using System;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Jump math of the reading-feed verse seek (ADR 0037, oracle
/// <c>apps/studybible-flutter/lib/reader/reader_controller.dart</c> _seekVerseChapter): the
/// virtualized feed keeps the row offsets private, so the seek iterates — each tick jumps by
/// an estimate measured on the realized rows as the ruler, until the wanted row itself is
/// realized and ScrollIntoView can land it exactly. Pure math lives here so the jump sizes
/// are pinned by tests; the UI loop is ReadingScreen.MainSeekStep.
/// </summary>
public static class MainSeekPlanner
{
    /// <summary>
    /// Attempt cap of one seek: the effective bound the pane-1 loop already lives with
    /// (ReadingScreen.PaneOneSeekStep gives up after 16), tighter than the oracle 40 —
    /// scaled jumps converge in a handful of steps, so 16 is generous.
    /// </summary>
    public const int AttemptCap = 16;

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
    /// Extra half-screen of the oracle jump (<c>+ 0.5</c>): the estimate deliberately overshoots
    /// past the edge row so the correction converges instead of crawling one row per tick.
    /// </summary>
    public const double OvershootScreens = 0.5;

    /// <summary>
    /// Next offset when some verse rows are realized: the span of realized verses stands in
    /// for one screenful, and the jump scales with the verse distance to the nearest realized
    /// edge — the oracle <c>pos.pixels ± viewportDimension * ((v - hi) / perScreen + 0.5)</c>.
    /// A want inside the realized span but not realized itself cannot be corrected further
    /// and keeps the offset. Clamped into [0, maxOffsetY].
    /// </summary>
    public static double ScaledJump(double offsetY, double viewportHeight, double maxOffsetY,
        int wantVerse, int realizedLo, int realizedHi)
    {
        double max = Math.Max(0, maxOffsetY);
        if (viewportHeight <= 0 || wantVerse <= 0)
        {
            return Math.Clamp(offsetY, 0, max);
        }
        if (realizedLo <= 0 || realizedHi < realizedLo || (wantVerse >= realizedLo && wantVerse <= realizedHi))
        {
            return Math.Clamp(offsetY, 0, max);
        }
        int perScreen = Math.Max(1, realizedHi - realizedLo + 1);
        double next;
        if (wantVerse > realizedHi)
        {
            next = offsetY + viewportHeight * ((double)(wantVerse - realizedHi) / perScreen + OvershootScreens);
        }
        else
        {
            next = offsetY - viewportHeight * ((double)(realizedLo - wantVerse) / perScreen + OvershootScreens);
        }
        return Math.Clamp(next, 0, max);
    }

    /// <summary>
    /// Next offset when nothing is realized yet (first layout): the oracle share-of-the-feed
    /// jump <c>maxScrollExtent * (idx + 1) / itemsTotal</c> — the verse index over the row
    /// count approximates how far down the feed the verse sits. Clamped into [0, maxOffsetY].
    /// </summary>
    public static double ProportionalJump(double maxOffsetY, int wantRowIndex, int rowCount)
    {
        double max = Math.Max(0, maxOffsetY);
        if (rowCount <= 0 || wantRowIndex < 0)
        {
            return 0;
        }
        return Math.Clamp(max * (wantRowIndex + 1) / rowCount, 0, max);
    }
}
