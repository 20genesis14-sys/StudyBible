using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AwAUI.UI;
using StudyBible.AppHost;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Inline-flow wiring of Stage 4 OQ 100: xref labels and footnote references become real spans
/// instead of one plain string, and a note card carries the selected-note tint of its marker.
/// </summary>
public class InlineFlowTests
{
    [Fact]
    public void Xref_labels_of_the_parallels_card_are_individual_clickable_spans()
    {
        var node = ReadingStudyPanel.ParallelsTab(
            new[] { "other" }, new[] { "Other" }, 0, _ => { },
            "parallel", "ru", "Быт 1:1; Пс 22:2", false, _ => { });

        var refs = Walk(node).OfType<AwAUI.UI.Span>()
            .Where(s => s.Class.ToString().Contains("sb-xref-ref", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(2, refs.Count);
        Assert.All(refs, span => Assert.NotNull(span.OnClick));
    }

    [Fact]
    public void Footnote_references_are_spans_and_the_markers_note_card_is_tinted()
    {
        var notes = new[]
        {
            new StudyBible.UI.AwAUI.StudyNote('f', "а", "см. Быт 1:1 и далее"),
            new StudyBible.UI.AwAUI.StudyNote('x', string.Empty, "Пс 22:2"),
        };
        var node = ReadingStudyPanel.NotesTab(notes, 1.0, 1, _ => { });

        var cards = Walk(node)
            .Where(e => e.Class.ToString().Contains("sb-study-card", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(2, cards.Count);
        Assert.False(cards[0].Class.ToString().Contains("selected-note", StringComparison.Ordinal));
        Assert.True(cards[1].Class.ToString().Contains("selected-note", StringComparison.Ordinal));
        Assert.Equal(2, Walk(node).OfType<AwAUI.UI.Span>()
            .Count(s => s.Class.ToString().Contains("sb-note-ref", StringComparison.Ordinal)));
    }

    [Fact]
    public void Semicolon_joined_layer_xrefs_still_parse_as_separate_navigation_targets()
    {
        var refs = InlineRefs.FindRefs("Быт 1:1; Пс 22:2-3");
        Assert.Equal(2, refs.Count);
        Assert.Equal(new InlineRef("GEN", 1, 1), refs[0].Ref);
        Assert.Equal(new InlineRef("PSA", 22, 2, 3), refs[1].Ref);
    }

    [Fact]
    public void The_screen_and_stylesheet_wire_touch_selection_and_superscript_markers()
    {
        string root = RepoRoot();
        string screen = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        string css = File.ReadAllText(Path.Combine(root, "dotnet", "src", "StudyBible.AppHost", "ShellStyles.cs"));

        Assert.Contains("SelectionChanged += OnSelectionChanged", screen, StringComparison.Ordinal);
        Assert.Contains("OnPanelPointerUp", screen, StringComparison.Ordinal);
        Assert.Contains("SelectionPanGate.SuppressesSwipe", screen, StringComparison.Ordinal);
        Assert.Contains("StudyChapterNotes.InlineParts", screen, StringComparison.Ordinal);
        Assert.Contains("OpenInlineRef", screen, StringComparison.Ordinal);
        Assert.Contains("user-select: text;", css, StringComparison.Ordinal);
        Assert.Contains("vertical-align: super;", css, StringComparison.Ordinal);
        Assert.Contains(".sb-study-card.selected-note", css, StringComparison.Ordinal);
        Assert.DoesNotContain(".sb-reading.study .sb-note-mark {\n              user-select: none;", css, StringComparison.Ordinal);
    }

    private static IEnumerable<ElementNode> Walk(Node node)
    {
        if (node is ElementNode element)
        {
            yield return element;
            foreach (var child in element.Children)
            {
                foreach (var nested in Walk(child))
                {
                    yield return nested;
                }
            }
        }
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
