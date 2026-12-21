using System;
using System.IO;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Study pane divider of the reading screen (open question 98): the pane takes a share of the
/// reading split inside the design range 0.25–0.75 — the delta rule of the Flutter split-divider,
/// so a press on the grab strip never moves the pane — and the share is a stored reader setting,
/// so a drag survives a restart and a broken value rolls back to the default instead of
/// collapsing a pane.
/// </summary>
public class StudyPaneSplitTests
{
    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(0.25, 0.25)]
    [InlineData(0.75, 0.75)]
    [InlineData(0.6, 0.6)]
    [InlineData(0.1, 0.25)]
    [InlineData(-1, 0.25)]
    [InlineData(0.9, 0.75)]
    [InlineData(2, 0.75)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(double.PositiveInfinity, 0.5)]
    public void A_requested_share_is_held_inside_the_design_range(double requested, double expected)
    {
        Assert.Equal(expected, ReaderSettings.ClampStudyPaneRatio(requested));
    }

    [Fact]
    public void A_dragged_share_is_rounded_so_the_stored_document_stays_short()
    {
        // The drag reads the pointer position every move: three decimals is under a pixel at any
        // window width and keeps ui_settings from carrying a 17-digit fraction.
        Assert.Equal(0.67, ReaderSettings.ClampStudyPaneRatio(0.6696035242290749));
        Assert.Equal(0.75, ReaderSettings.ClampStudyPaneRatio(0.7496));
    }

    [Theory]
    // Pressed at x = 1000 in a split of 908 px (a 1120 px window: rail 212). The pane sits on the
    // right, so a pointer that travels right leaves it a smaller share, and the travel is measured
    // over the split width — the delta rule of the Flutter split-divider.
    [InlineData(0.5, 1000, 0.5)]    // no travel
    [InlineData(0.5, 800, 0.72)]    // 200 px left: 0.5 + 200/908
    [InlineData(0.5, 0, 0.75)]      // dragged far left stops on the bound
    [InlineData(0.5, 2000, 0.25)]   // dragged far right stops on the bound
    [InlineData(0.75, 1100, 0.64)]  // from the wide pane: 0.75 - 100/908
    [InlineData(0.25, 600, 0.69)]   // from the narrow pane: 0.25 + 400/908
    public void The_share_follows_the_pointer_travel_over_the_split(
        double startRatio, double pointerX, double expected)
    {
        Assert.Equal(expected, StudyPaneSplit.DraggedRatio(startRatio, pointerX, 1000, 908), 2);
    }

    [Theory]
    // A press anywhere on the 8 px grab strip — left edge, bar, right edge — with no travel must
    // leave the pane exactly where it was: the share is the one the drag started with, not a
    // coordinate of the strip.
    [InlineData(0.5)]
    [InlineData(0.25)]
    [InlineData(0.75)]
    [InlineData(0.4)]
    public void Pressing_the_grab_strip_never_moves_the_pane(double startRatio)
    {
        double stripLeft = 212 + ((1 - startRatio) * 908) - 8;
        foreach (double x in new[] { stripLeft, stripLeft + 4, stripLeft + 8 })
        {
            Assert.Equal(startRatio, StudyPaneSplit.DraggedRatio(startRatio, x, x, 908), 6);
        }
    }

    [Theory]
    // One pixel of travel is 1/908 of the share — 0.499, the figure of the live A/B on the published
    // binary — and the whole 8 px strip is 8/908, 0.491. Neither depends on where on the strip the
    // press landed, so no step of the drag is a jump.
    [InlineData(658, 658 + 1, 0.499)]
    [InlineData(662, 662 + 1, 0.499)]
    [InlineData(666, 666 + 1, 0.499)]
    [InlineData(658, 658 + 8, 0.491)]
    [InlineData(662, 662 + 8, 0.491)]
    [InlineData(666, 666 + 8, 0.491)]
    public void Travel_of_one_pixel_and_of_the_whole_strip_moves_the_share_by_that_much(
        double startX, double pointerX, double expected)
    {
        Assert.Equal(expected, StudyPaneSplit.DraggedRatio(0.5, pointerX, startX, 908), 3);
    }

    [Fact]
    public void The_travel_does_not_depend_on_where_on_the_strip_the_press_landed()
    {
        // The same travel gives the same share from the left edge, the bar and the right edge of the
        // 8 px strip: the press point itself is never part of the share.
        double fromLeftEdge = StudyPaneSplit.DraggedRatio(0.5, 658 + 8, 658, 908);
        double fromBar = StudyPaneSplit.DraggedRatio(0.5, 662 + 8, 662, 908);
        double fromRightEdge = StudyPaneSplit.DraggedRatio(0.5, 666 + 8, 666, 908);
        Assert.Equal(0.491, fromLeftEdge, 3);
        Assert.Equal(fromLeftEdge, fromBar, 3);
        Assert.Equal(fromLeftEdge, fromRightEdge, 3);
        Assert.Equal(0.499, StudyPaneSplit.DraggedRatio(0.5, 662 + 1, 662, 908), 3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    [InlineData(double.NaN)]
    public void A_split_without_a_width_keeps_the_share_the_drag_started_with(double splitWidth)
    {
        Assert.Equal(0.6, StudyPaneSplit.DraggedRatio(0.6, 500, 400, splitWidth));
        Assert.Equal(0.5, StudyPaneSplit.DraggedRatio(ReaderSettings.DefaultStudyPaneRatio, 100, 0, splitWidth));
    }

    [Fact]
    public void A_broken_pointer_keeps_the_share_the_drag_started_with()
    {
        Assert.Equal(0.5, StudyPaneSplit.DraggedRatio(0.5, double.NaN, 400, 1120));
        Assert.Equal(0.5, StudyPaneSplit.DraggedRatio(0.5, 500, double.NaN, 1120));
    }

    [Fact]
    public void A_starting_share_outside_the_range_is_clamped_before_the_travel_is_applied()
    {
        Assert.Equal(0.75, StudyPaneSplit.DraggedRatio(0.9, 400, 400, 908));
        Assert.Equal(0.25, StudyPaneSplit.DraggedRatio(0.1, 400, 400, 908));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.25)]
    [InlineData(0.75)]
    [InlineData(0.4)]
    public void A_stored_share_survives_a_save_and_a_load(double ratio)
    {
        var settings = new ReaderSettings { StudyPaneRatio = ratio };
        var parsed = ReaderSettingsStore.Parse(ReaderSettingsStore.Serialize(settings));
        Assert.Equal(ratio, parsed.StudyPaneRatio, 6);
    }

    [Theory]
    [InlineData(0.1, 0.5)]
    [InlineData(0.9, 0.5)]
    [InlineData(-0.5, 0.5)]
    [InlineData(double.NaN, 0.5)]
    [InlineData(0.3, 0.3)]
    public void A_stored_share_outside_the_range_rolls_back_to_the_default(double stored, double expected)
    {
        Assert.Equal(expected, (new ReaderSettings { StudyPaneRatio = stored }).Normalized().StudyPaneRatio, 6);
    }

    [Fact]
    public void A_stored_share_that_is_not_a_number_reads_as_the_default()
    {
        Assert.Equal(0.5, ReaderSettingsStore.Parse("{\"studyPaneRatio\":\"wide\"}").StudyPaneRatio);
        Assert.Equal(0.35, ReaderSettingsStore.Parse("{\"studyPaneRatio\":0.35}").StudyPaneRatio, 6);
    }

    [Fact]
    public void The_default_document_carries_the_default_share()
    {
        Assert.Contains("\"studyPaneRatio\":0.5", ReaderSettingsStore.Serialize(ReaderSettings.Default), StringComparison.Ordinal);
    }

    [Fact]
    public void The_screen_and_the_style_sheet_carry_the_divider_the_drag_is_wired_to()
    {
        // The drag lives on one class name: the reading screen puts it on the grab strip and the
        // style sheet gives it the col-resize cursor and the width the constant names, so the
        // three cannot drift apart unnoticed.
        string root = RepoRoot();
        string screen = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        string css = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ShellStyles.cs"));
        Assert.Contains("\"sb-study-divider\"", screen, StringComparison.Ordinal);
        Assert.Contains(".sb-study-divider {", css, StringComparison.Ordinal);
        Assert.Contains("col-resize", css, StringComparison.Ordinal);
        Assert.Contains("flex: 0 0 " + StudyPaneSplit.DividerWidth.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "px;",
            css, StringComparison.Ordinal);
        Assert.Contains("SetPointerCapture", screen, StringComparison.Ordinal);
        Assert.Contains("StudyPaneSplit.DraggedRatio", screen, StringComparison.Ordinal);
    }

    [Fact]
    public void The_divider_belongs_to_the_wide_window_only()
    {
        // A narrow window keeps the bottom sheet of its own 62 % size: the reading screen adds the
        // grab strip in the wide branch alone, so a sheet never takes a drag that moves a share
        // it does not use.
        string screen = File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        int start = screen.IndexOf("private Node BuildStudyBody(", StringComparison.Ordinal);
        Assert.True(start >= 0, "missing BuildStudyBody");
        int end = screen.IndexOf("private Node BuildStudyDivider()", start, StringComparison.Ordinal);
        Assert.True(end > start, "missing BuildStudyDivider");
        string body = screen.Substring(start, end - start);
        int guard = body.IndexOf("if (!narrow)", StringComparison.Ordinal);
        int divider = body.IndexOf("BuildStudyDivider()", StringComparison.Ordinal);
        Assert.True(guard >= 0 && divider > guard, "BuildStudyDivider must sit behind if (!narrow)");
        Assert.Equal(1, CountOf(body, "BuildStudyDivider()"));
    }

    private static int CountOf(string text, string needle)
    {
        int count = 0;
        for (int at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0;
            at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root not found above " + AppContext.BaseDirectory);
    }
}
