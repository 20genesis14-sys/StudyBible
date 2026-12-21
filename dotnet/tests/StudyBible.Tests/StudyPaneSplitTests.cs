using System;
using System.IO;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Study pane divider of the reading screen (open question 98): the pane takes a share of the
/// reading split inside the design range 0.25–0.75 — the same rule the Flutter split-divider
/// uses — and the share is a stored reader setting, so a drag survives a restart and a broken
/// value rolls back to the default instead of collapsing a pane.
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
    // The pane sits on the right: a divider in the middle leaves half of the split to each side.
    [InlineData(560, 1120, 0.5)]
    [InlineData(280, 1120, 0.75)]
    [InlineData(840, 1120, 0.25)]
    // Dragged to either edge the share stops at the bound of the design range.
    [InlineData(0, 1120, 0.75)]
    [InlineData(1120, 1120, 0.25)]
    [InlineData(1400, 1120, 0.25)]
    public void The_share_follows_the_divider_position_in_the_split(double dividerX, double splitWidth, double expected)
    {
        Assert.Equal(expected, StudyPaneSplit.RatioAt(dividerX, splitWidth), 6);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    [InlineData(double.NaN)]
    public void A_split_without_a_width_keeps_the_default_share(double splitWidth)
    {
        Assert.Equal(ReaderSettings.DefaultStudyPaneRatio, StudyPaneSplit.RatioAt(100, splitWidth));
    }

    [Fact]
    public void A_broken_divider_position_keeps_the_default_share()
    {
        Assert.Equal(ReaderSettings.DefaultStudyPaneRatio, StudyPaneSplit.RatioAt(double.NaN, 1120));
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
        // style sheet gives it the col-resize cursor, so the two cannot drift apart unnoticed.
        string root = RepoRoot();
        string screen = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        string css = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ShellStyles.cs"));
        Assert.Contains("\"sb-study-divider\"", screen, StringComparison.Ordinal);
        Assert.Contains(".sb-study-divider {", css, StringComparison.Ordinal);
        Assert.Contains("col-resize", css, StringComparison.Ordinal);
        Assert.Contains("SetPointerCapture", screen, StringComparison.Ordinal);
        Assert.Contains("StudyPaneSplit.RatioAt", screen, StringComparison.Ordinal);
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
