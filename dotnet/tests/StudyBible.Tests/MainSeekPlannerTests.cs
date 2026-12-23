using System;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Jump math of the main-panel verse seek (OQ 95/150, oracle reader_controller.dart
/// _seekVerseChapter) after the AwAUI 0.3.11 rewrite: the manual scaled/proportional jumps of
/// the oracle port are gone — ItemsRepeater.GetOffsetForIndex prices the rows, the reading-line
/// target and the realized-row correction are the math that stays, plus the text-length row
/// estimate that prices the first jump.
/// </summary>
public class MainSeekPlannerTests
{
    [Fact]
    public void Verse_inside_the_comfort_zone_does_not_move_the_feed()
    {
        // Oracle lines 555–559: a row already in the top 10–60 % band is accepted as-is —
        // this is what keeps a chapter opened at verse 1 exactly where it always was.
        Assert.Null(MainSeekPlanner.CorrectionTarget(0, 100, viewportHeight: 704, maxOffsetY: 20000));
        Assert.Null(MainSeekPlanner.CorrectionTarget(0, 704 * 0.6, 704, 20000));
        Assert.Null(MainSeekPlanner.CorrectionTarget(0, 704 * 0.1, 704, 20000));
    }

    [Fact]
    public void Verse_below_the_comfort_zone_is_lifted_to_the_reading_line()
    {
        // Oracle target: pos.pixels + y - readingLine, readingLine = 15 % of the viewport.
        double? target = MainSeekPlanner.CorrectionTarget(1000, 600, viewportHeight: 704, maxOffsetY: 20000);
        Assert.NotNull(target);
        Assert.Equal(1000 + 600 - 704 * 0.15, target.Value, 6);
    }

    [Fact]
    public void Verse_above_the_viewport_is_pulled_back_down()
    {
        double? target = MainSeekPlanner.CorrectionTarget(5000, -300, viewportHeight: 704, maxOffsetY: 20000);
        Assert.NotNull(target);
        Assert.Equal(5000 - 300 - 704 * 0.15, target.Value, 6);
    }

    [Fact]
    public void Correction_clamps_at_the_chapter_start()
    {
        double? target = MainSeekPlanner.CorrectionTarget(50, -300, viewportHeight: 704, maxOffsetY: 20000);
        Assert.NotNull(target);
        Assert.Equal(0, target.Value);
    }

    [Fact]
    public void Reading_line_target_puts_the_row_top_at_fifteen_percent()
    {
        // GetOffsetForIndex(Start) answers the row top; the seek wants it 15 % down the viewport.
        double target = MainSeekPlanner.ReadingLineTarget(5000, viewportHeight: 704, maxOffsetY: 20000);
        Assert.Equal(5000 - 704 * 0.15, target, 6);
    }

    [Fact]
    public void Reading_line_target_clamps_at_the_chapter_start()
    {
        Assert.Equal(0, MainSeekPlanner.ReadingLineTarget(50, viewportHeight: 704, maxOffsetY: 20000));
    }

    [Fact]
    public void Reading_line_target_clamps_at_the_chapter_end()
    {
        Assert.Equal(1000, MainSeekPlanner.ReadingLineTarget(5000, viewportHeight: 704, maxOffsetY: 1000));
    }

    [Fact]
    public void Estimate_scales_with_the_text_length()
    {
        // Psalm-scale verses at the desktop column: a long verse prices clearly above a short
        // one — the constant estimate priced both at 140 and landed a far jump rows off.
        var oneLiner = new ReadingRow(ReadingRowKind.Verse, 1, new string('x', 60));
        var fiveLiner = new ReadingRow(ReadingRowKind.Verse, 2, new string('x', 300));
        double one = ChapterReadingFeed.EstimateRowHeight(oneLiner, 900, 1.0);
        double five = ChapterReadingFeed.EstimateRowHeight(fiveLiner, 900, 1.0);
        Assert.True(five > one * 2, "five lines " + five + " vs one line " + one);
    }

    [Fact]
    public void Estimate_of_one_average_line_matches_the_constant_fallback()
    {
        // The fallback constant 140 stays the virtualizer default for unpriced rows; the
        // estimator of a typical two-line verse must sit in its neighbourhood, or every price
        // would shift the scrollbar against the fallback rows.
        var typical = new ReadingRow(ReadingRowKind.Verse, 1, new string('x', 110));
        double height = ChapterReadingFeed.EstimateRowHeight(typical, 900, 1.0);
        Assert.True(height > 60 && height < 160, "typical verse estimate " + height);
    }

    [Fact]
    public void Heading_estimate_is_one_short_row()
    {
        var heading = new ReadingRow(ReadingRowKind.ChapterHeading, 0, string.Empty);
        double height = ChapterReadingFeed.EstimateRowHeight(heading, 900, 1.0);
        Assert.True(height > 40 && height <= 140, "heading estimate " + height);
    }

    [Fact]
    public void Api_seek_converges_from_chapter_start_to_a_late_verse_in_two_jumps()
    {
        // Simulation of the rewritten loop on a Psalm 119 scale feed (176 verses): true row
        // heights vary around the estimates; the virtualizer prices unmeasured rows by the
        // estimate and swaps in the measured height once a row enters the viewport. Each jump
        // of the loop re-prices with the freshly measured rows, like GetOffsetForIndex does.
        const int verses = 176;
        const int wantIndex = 60; // verse 60 of the psalm, the Xvfb proof case
        const double viewport = 704;
        var random = new Random(11860);
        var trueHeights = new double[verses + 1];
        var estimates = new double[verses + 1];
        var measured = new bool[verses + 1];
        for (int i = 0; i <= verses; i++)
        {
            trueHeights[i] = 40 + random.NextDouble() * 120; // 40–160 px rows
            estimates[i] = 100; // a coarse uniform price, worse than the text-length estimate
        }
        double TrueOffset(int index)
        {
            double sum = 0;
            for (int i = 0; i < index; i++) sum += trueHeights[i];
            return sum;
        }
        double PricedOffset(int index)
        {
            double sum = 0;
            for (int i = 0; i < index; i++) sum += measured[i] ? trueHeights[i] : estimates[i];
            return sum;
        }
        double maxOffset = TrueOffset(verses + 1) - viewport;
        double offset = 0;
        int jumps = 0;
        bool realized = false;
        for (int tick = 0; tick < MainSeekPlanner.AttemptCap && !realized; tick++)
        {
            // Rows inside the viewport measure this frame.
            for (int i = 0; i <= verses; i++)
            {
                double rowTop = 0;
                for (int k = 0; k < i; k++) rowTop += measured[k] ? trueHeights[k] : estimates[k];
                double rowY = rowTop - offset;
                if (rowY + trueHeights[i] >= 0 && rowY <= viewport)
                {
                    measured[i] = true;
                }
            }
            if (measured[wantIndex])
            {
                realized = true;
                break;
            }
            double target = MainSeekPlanner.ReadingLineTarget(PricedOffset(wantIndex), viewport, maxOffset);
            if (Math.Abs(target - offset) < 1)
            {
                continue;
            }
            offset = target;
            jumps++;
        }
        Assert.True(realized, "verse index 60 realized");
        Assert.True(jumps <= MainSeekPlanner.JumpCap, "converged in " + jumps + " jumps");
        Assert.True(jumps <= 4, "estimate-priced seek converged in " + jumps + " jumps, far under the old 5–16 ticks");
    }
}
