using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Jump math of the main-panel verse seek (OQ 95/150, oracle reader_controller.dart
/// _seekVerseChapter): scaled jumps measured on the realized verse span with the half-screen
/// overshoot, the proportional first-layout jump, and the edge clamps.
/// </summary>
public class MainSeekPlannerTests
{
    [Fact]
    public void Forward_jump_scales_with_verse_distance_over_realized_span()
    {
        // 10 verses realized (one screenful), want 30 past the edge: 3 + 0.5 screens forward.
        double next = MainSeekPlanner.ScaledJump(0, 500, 100000, wantVerse: 40, realizedLo: 1, realizedHi: 10);
        Assert.Equal(500 * ((40 - 10) / 10.0 + 0.5), next, 6);
    }

    [Fact]
    public void Backward_jump_moves_toward_a_verse_above_the_realized_span()
    {
        double next = MainSeekPlanner.ScaledJump(5000, 500, 100000, wantVerse: 3, realizedLo: 20, realizedHi: 29);
        Assert.Equal(5000 - 500 * ((20 - 3) / 10.0 + 0.5), next, 6);
    }

    [Fact]
    public void Jump_clamps_at_the_chapter_start()
    {
        double next = MainSeekPlanner.ScaledJump(100, 500, 100000, wantVerse: 1, realizedLo: 30, realizedHi: 39);
        Assert.Equal(0, next);
    }

    [Fact]
    public void Jump_clamps_at_the_chapter_end()
    {
        double next = MainSeekPlanner.ScaledJump(900, 500, 1000, wantVerse: 150, realizedLo: 1, realizedHi: 10);
        Assert.Equal(1000, next);
    }

    [Fact]
    public void Want_inside_the_realized_span_keeps_the_offset()
    {
        double next = MainSeekPlanner.ScaledJump(700, 500, 100000, wantVerse: 5, realizedLo: 1, realizedHi: 10);
        Assert.Equal(700, next);
    }

    [Fact]
    public void Proportional_jump_follows_the_oracle_share_of_the_feed()
    {
        // Oracle: maxScrollExtent * (idx + 1) / itemsTotal.
        double next = MainSeekPlanner.ProportionalJump(20000, wantRowIndex: 59, rowCount: 120);
        Assert.Equal(20000 * 60.0 / 120, next, 6);
    }

    [Fact]
    public void Proportional_jump_of_an_empty_feed_is_the_chapter_start()
    {
        Assert.Equal(0, MainSeekPlanner.ProportionalJump(20000, 5, 0));
    }

    [Fact]
    public void Proportional_jump_clamps_into_the_scroll_range()
    {
        Assert.Equal(1000, MainSeekPlanner.ProportionalJump(1000, 200, 120));
    }

    [Fact]
    public void Attempt_cap_matches_the_pane_one_bound()
    {
        Assert.Equal(16, MainSeekPlanner.AttemptCap);
    }

    [Fact]
    public void Scaled_jump_converges_from_chapter_start_to_a_late_verse_in_few_steps()
    {
        // Simulation of the iterate-and-correct loop: feed of uniform rows, 10 verses per
        // screen; each jump realizes the span around the landing offset. Verse 60 of 176
        // (Psalm 119 scale) must land inside the attempt cap.
        const double rowHeight = 50;
        const double viewport = 500;
        double offset = 0;
        int steps = 0;
        for (; steps < MainSeekPlanner.AttemptCap; steps++)
        {
            int lo = (int)(offset / rowHeight) + 1;
            int hi = lo + 9;
            double next = MainSeekPlanner.ScaledJump(offset, viewport, 176 * rowHeight - viewport, 60, lo, hi);
            if (lo <= 60 && 60 <= hi)
            {
                break;
            }
            if (next == offset)
            {
                break;
            }
            offset = next;
        }
        int finalLo = (int)(offset / rowHeight) + 1;
        Assert.True(60 >= finalLo && 60 <= finalLo + 9, "verse 60 realized after " + steps + " steps, offset " + offset);
        Assert.True(steps < MainSeekPlanner.AttemptCap, "converged in " + steps + " steps");
    }
}
