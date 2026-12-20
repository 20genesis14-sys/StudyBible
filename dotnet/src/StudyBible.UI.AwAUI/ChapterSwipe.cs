using System;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Swipe decision of the reading screen (Stage 3 M4): a horizontal drag starts only after
/// <see cref="StartDistance"/> CSS px and only when it dominates the vertical axis by
/// <see cref="StartRatio"/> (the design start zone |dx| &gt; 26 and |dx| &gt; 1.5·|dy|);
/// on release <see cref="Decide"/> commits to the neighbouring chapter or snaps back.
/// Pure arithmetic and state, so the thresholds and the release cases are pinned by tests.
/// </summary>
public static class ChapterSwipe
{
    /// <summary>Distance a drag must exceed before the swipe starts (MaxDistance of the recognizer).</summary>
    public const double StartDistance = 26;

    /// <summary>
    /// Horizontal dominance of the start zone: |dx| must exceed 1.5·|dy|. AwAUI 0.2.26 applies
    /// <c>PanGestureRecognizer.AxisLockRatio</c> only when both axes are allowed; with
    /// <c>Axis = PanAxis.X</c> the recognizer itself rejects |dy| &gt;= |dx| and this ratio is
    /// checked by <see cref="CanStart"/>.
    /// </summary>
    public const double StartRatio = 1.5;

    /// <summary>Fraction of the panel width a drag must cross to commit without a flick.</summary>
    public const double CommitFraction = 0.25;

    /// <summary>Release velocity in CSS px/s that commits a swipe in the drag direction.</summary>
    public const double CommitVelocity = 400;

    /// <summary>
    /// True when a pan sample falls inside the swipe start zone: horizontal travel past
    /// <see cref="StartDistance"/> that is larger than <see cref="StartRatio"/> times the
    /// vertical travel. Non-finite samples never start a swipe.
    /// </summary>
    public static bool CanStart(double totalX, double totalY)
    {
        if (double.IsNaN(totalX) || double.IsNaN(totalY) || double.IsInfinity(totalX) || double.IsInfinity(totalY))
        {
            return false;
        }
        double dx = Math.Abs(totalX);
        double dy = Math.Abs(totalY);
        return dx > StartDistance && dx > StartRatio * dy;
    }

    /// <summary>
    /// Outcome of a finished swipe: <c>1</c> — previous chapter (drag to the right), <c>-1</c> —
    /// next chapter (drag to the left), <c>0</c> — snap back. Attempts to swipe past the first
    /// or last chapter of the book snap back; a flick only counts in the direction of the drag.
    /// </summary>
    public static int Decide(double totalX, double velocityX, double width, bool hasPrevious, bool hasNext)
    {
        if (double.IsNaN(totalX) || double.IsNaN(velocityX) || width <= 0 || totalX == 0)
        {
            return 0;
        }
        bool right = totalX > 0;
        bool draggedFar = Math.Abs(totalX) > CommitFraction * width;
        bool flicked = right ? velocityX > CommitVelocity : velocityX < -CommitVelocity;
        if (!draggedFar && !flicked)
        {
            return 0;
        }
        return right ? (hasPrevious ? 1 : 0) : (hasNext ? -1 : 0);
    }
}

/// <summary>
/// State machine of one reading-screen swipe (Stage 3 M4): the screen mirrors its
/// <see cref="Offset"/>, <see cref="Animating"/> and <see cref="Commit"/> into the bound CSS
/// transform, while the transitions themselves live here so they can be tested. A diagonal
/// drag inside the recognizer's axis still never starts the swipe (<see cref="CanStart"/>),
/// and releasing or cancelling with no visible offset resets the state at once instead of
/// waiting for a transitionend that would never come.
/// </summary>
public sealed class ChapterSwipeSession
{
    /// <summary>The swipe is following the finger (the start zone was entered).</summary>
    public bool Engaged { get; private set; }

    /// <summary>A CSS transition is armed (slide back, slide out or commit slide) for <see cref="Offset"/>.</summary>
    public bool Animating { get; private set; }

    /// <summary>Chapter delta chosen by the release: 1 previous, -1 next, 0 none.</summary>
    public int Commit { get; private set; }

    /// <summary>Current CSS translate offset in CSS px.</summary>
    public double Offset { get; private set; }

    /// <summary>A new pan started: prior transition and commit state are dropped.</summary>
    public void Started()
    {
        Engaged = false;
        Animating = false;
        Commit = 0;
        Offset = 0;
    }

    /// <summary>
    /// Feed a pan sample; returns true when the offset changed (the swipe is engaged and the
    /// finger moved). A sample outside the start zone does not engage, and a sample arriving
    /// while a transition is armed is ignored.
    /// </summary>
    public bool Changed(double totalX, double totalY)
    {
        if (Animating)
        {
            return false;
        }
        if (!Engaged)
        {
            if (!ChapterSwipe.CanStart(totalX, totalY))
            {
                return false;
            }
            Engaged = true;
        }
        Offset = totalX;
        return true;
    }

    /// <summary>
    /// The finger lifted: decides the commit and the target offset. Returns true when a CSS
    /// transition must run (<see cref="Animating"/> is set, with <see cref="Offset"/> at the
    /// snap-back zero, the snap-back zero from a visible drag, or the committed panel edge);
    /// returns false when the state was reset at once — a swipe that never engaged, or a
    /// release with less than 1 px of visible offset, has no transition to wait for.
    /// </summary>
    public bool Ended(double totalX, double velocityX, double width, bool hasPrevious, bool hasNext)
    {
        if (!Engaged)
        {
            Reset();
            return false;
        }
        int commit = ChapterSwipe.Decide(totalX, velocityX, width, hasPrevious, hasNext);
        Engaged = false;
        if (commit == 0 && Math.Abs(Offset) < 1)
        {
            Reset();
            return false;
        }
        Commit = commit;
        Animating = true;
        Offset = commit == 0 ? 0 : commit * width;
        return true;
    }

    /// <summary>
    /// The pointer was cancelled: returns true when a visible offset must animate back to
    /// zero, false when the state was reset at once (nothing was moved on screen).
    /// </summary>
    public bool Cancelled()
    {
        Engaged = false;
        Commit = 0;
        if (Math.Abs(Offset) < 1)
        {
            Reset();
            return false;
        }
        Animating = true;
        Offset = 0;
        return true;
    }

    /// <summary>
    /// The CSS transform transition finished: returns the committed chapter delta and clears
    /// the swipe state. A stray transitionend (no transition armed) returns 0 and changes nothing.
    /// </summary>
    public int TransitionEnded()
    {
        if (!Animating)
        {
            return 0;
        }
        int commit = Commit;
        Reset();
        return commit;
    }

    private void Reset()
    {
        Engaged = false;
        Animating = false;
        Commit = 0;
        Offset = 0;
    }
}
