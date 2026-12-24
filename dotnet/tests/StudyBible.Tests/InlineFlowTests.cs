using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.UI;
using Div = StudyBible.AppHost.Div;
using StudyBible.AppHost;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Inline-flow wiring of Stage 4 OQ 100: xref labels and footnote references become real spans
/// instead of one plain string, and a note card carries the selected-note tint of its marker.
/// The click tests mount the real nodes in a UIRoot and dispatch the same Click channel AwAUI
/// raises for both mouse and touch; they count the callback instead of only checking that a
/// handler exists.
/// </summary>
public class InlineFlowTests
{
    [Fact]
    public void Xref_click_dispatches_the_exact_reference_once()
    {
        var opened = new List<InlineRef>();
        var node = ReadingStudyPanel.ParallelsTab(
            new[] { "other" }, new[] { "Other" }, 0, _ => { },
            "parallel", "ru", "Быт 1:1; Пс 22:2", false, opened.Add);

        var root = new UIRoot();
        root.Mount(node);
        var labels = Walk(root.RootElement).Where(e => HasClass(e, "sb-xref-ref-text")).ToList();
        var boxes = Walk(root.RootElement).Where(e => HasClass(e, "sb-xref-ref")).ToList();
        Assert.Equal(2, labels.Count);
        Assert.Equal(2, boxes.Count);

        root.Input.DispatchClick(labels[0]);
        Assert.Equal(new[] { new InlineRef("GEN", 1, 1) }, opened);

        root.Input.DispatchClick(boxes[1]);
        Assert.Equal(new[] { new InlineRef("GEN", 1, 1), new InlineRef("PSA", 22, 2) }, opened);
    }

    [Fact]
    public void Footnote_reference_click_dispatches_the_exact_reference_once()
    {
        var opened = new List<InlineRef>();
        var notes = new[]
        {
            new StudyBible.UI.AwAUI.StudyNote('f', "а", "см. Быт 1:1 и далее"),
        };
        var node = ReadingStudyPanel.NotesTab(notes, 1.0, openRef: opened.Add);

        var root = new UIRoot();
        root.Mount(node);
        var reference = Walk(root.RootElement).Single(e => HasClass(e, "sb-note-ref"));
        root.Input.DispatchClick(reference);

        Assert.Equal(new[] { new InlineRef("GEN", 1, 1) }, opened);
    }

    [Fact]
    public void Selection_bubble_action_click_fires_once_from_the_nested_text()
    {
        int note = 0;
        int bookmark = 0;
        int copy = 0;
        int delete = 0;
        var node = ReadingStudyPanel.SelectionBubble(-1, _ => { }, () => note++, () => copy++, () => delete++, () => bookmark++);
        var root = new UIRoot();
        root.Mount(node);

        var actions = Walk(root.RootElement).Where(e => HasClass(e, "sb-study-action")).ToList();
        Assert.Equal(4, actions.Count);
        var copyText = actions[2].Children.Single();
        root.Input.DispatchClick(copyText);

        Assert.Equal(0, note);
        Assert.Equal(0, bookmark);
        Assert.Equal(1, copy);
        Assert.Equal(0, delete);
    }

    [Fact]
    public void Interactive_inline_nodes_use_click_without_a_parallel_tap_channel()
    {
        var parallels = ReadingStudyPanel.ParallelsTab(
            new[] { "other" }, new[] { "Other" }, 0, _ => { },
            "parallel", "ru", "Быт 1:1", false, _ => { });
        var notes = ReadingStudyPanel.NotesTab(new[]
        {
            new StudyBible.UI.AwAUI.StudyNote('f', "а", "Быт 1:1"),
        }, 1.0, openRef: _ => { });
        var bubble = ReadingStudyPanel.SelectionBubble(-1, _ => { }, () => { }, () => { }, () => { }, () => { });

        foreach (var node in new[] { parallels, notes, bubble })
        {
            foreach (var element in Walk(node).OfType<ElementNode>())
            {
                string classes = element.Class.ToString();
                if (classes.Contains("sb-xref-ref", StringComparison.Ordinal)
                    || classes.Contains("sb-note-ref", StringComparison.Ordinal)
                    || classes.Contains("sb-study-action", StringComparison.Ordinal))
                {
                    Assert.Null(element.OnTap);
                }
            }
        }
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
    public void Selection_snapshot_uses_textcontent_ranges_when_selected_text_is_empty()
    {
        var first = MountedText("abcdef");
        var second = MountedText("ghij");
        var ranges = new (Element Element, int Start, int End)[]
        {
            (first, 1, 4),
            (second, 0, 2),
        };

        Assert.Equal("bcd gh", StudyInteractionGuards.SnapshotSelectedText(string.Empty, ranges));
        Assert.Equal("live", StudyInteractionGuards.SnapshotSelectedText(" live ", ranges));
        Assert.Equal(string.Empty, StudyInteractionGuards.SnapshotSelectedText(string.Empty,
            Array.Empty<(Element Element, int Start, int End)>()));
    }

    [Fact]
    public void Selection_actions_use_the_snapshot_after_the_bubble_press_clears_live_selection()
    {
        var liveElement = MountedText("live");
        var snapshotElement = MountedText("snapshot");
        var live = new[] { (Element: liveElement, Start: 0, End: 4) };
        var snapshot = new[] { (Element: snapshotElement, Start: 0, End: 8) };

        var liveResult = StudyInteractionGuards.EffectiveSelectionRanges(true, live, snapshot).ToList();
        Assert.Single(liveResult);
        Assert.Same(liveElement, liveResult[0].Element);

        var snapshotResult = StudyInteractionGuards.EffectiveSelectionRanges(false, live, snapshot).ToList();
        Assert.Single(snapshotResult);
        Assert.Same(snapshotElement, snapshotResult[0].Element);
        Assert.Equal((0, 8), (snapshotResult[0].Start, snapshotResult[0].End));
    }

    [Fact]
    public void Inline_reference_and_note_index_guards_reject_out_of_range_values()
    {
        Assert.True(StudyInteractionGuards.CanOpenInlineRef(new InlineRef("GEN", 1, 1)));
        Assert.False(StudyInteractionGuards.CanOpenInlineRef(new InlineRef("GEN", 0, 1)));
        Assert.False(StudyInteractionGuards.CanOpenInlineRef(new InlineRef("GEN", 1, 0)));
        Assert.False(StudyInteractionGuards.CanOpenInlineRef(new InlineRef("GEN", -1, -1)));

        Assert.True(StudyInteractionGuards.IsValidNoteIndex(0, 1));
        Assert.True(StudyInteractionGuards.IsValidNoteIndex(1, 2));
        Assert.False(StudyInteractionGuards.IsValidNoteIndex(-1, 2));
        Assert.False(StudyInteractionGuards.IsValidNoteIndex(2, 2));
    }

    [Fact]
    public void Synodal_esther_and_noncanonical_abbreviations_parse_to_their_catalog_codes()
    {
        // The synodal profile prints Esther as Есф (data/profiles/books.tsv abbr_syn) — the form
        // the Parallels card shows after localization.
        var est = InlineRefs.FindRefs("Есф 4:14; Притч 21:1");
        Assert.Equal(2, est.Count);
        Assert.Equal(new InlineRef("EST", 4, 14), est[0].Ref);
        Assert.Equal(new InlineRef("PRO", 21, 1), est[1].Ref);

        Assert.Equal(new InlineRef("TOB", 1, 1), InlineRefs.FindRefs("Тов 1:1").Single().Ref);
        Assert.Equal(new InlineRef("JDT", 2, 3), InlineRefs.FindRefs("Иудф 2:3").Single().Ref);
        Assert.Equal(new InlineRef("WIS", 2, 3), InlineRefs.FindRefs("Прем 2:3").Single().Ref);
        Assert.Equal(new InlineRef("SIR", 2, 3), InlineRefs.FindRefs("Сир 2:3").Single().Ref);
        Assert.Equal(new InlineRef("BAR", 1, 15), InlineRefs.FindRefs("Вар 1:15").Single().Ref);
        Assert.Equal(new InlineRef("1MA", 3, 4), InlineRefs.FindRefs("1Мак 3:4").Single().Ref);
        Assert.Equal(new InlineRef("TOB", 1, 1), InlineRefs.FindRefs("Tob 1:1").Single().Ref);
        Assert.Equal(new InlineRef("SIR", 2, 3), InlineRefs.FindRefs("Sir 2:3").Single().Ref);
    }

    [Fact]
    public void CamelCase_abbreviations_are_outside_the_scanner_and_the_tail_deviation_is_pinned()
    {
        // «Мол ман» with a space is the one Prayer-of-Manasseh form the scanner takes.
        Assert.Equal(new InlineRef("MAN", 1, 1), InlineRefs.FindRefs("Мол ман 1:1").Single().Ref);

        // CamelCase abbreviations (МолМан, PrMan, EpJer in data/profiles/books.tsv) do not parse:
        // the oracle-compatible pattern takes one capital letter followed by lowercase only.
        // The unparsed text still renders as plain text in the Parallels row — nothing is lost.
        Assert.Empty(InlineRefs.FindRefs("PrMan 1:1"));
        Assert.Empty(InlineRefs.FindRefs("МолМан 1:1"));

        // Known deviation, pre-M6 and oracle-shared: «EpJer 6:1» parses the tail as Jeremiah.
        var tail = InlineRefs.FindRefs("EpJer 6:1");
        Assert.Equal(new InlineRef("JER", 6, 1), tail.Single().Ref);
    }

    [Fact]
    public void A_reference_the_scanner_misses_still_shows_as_plain_text_in_the_parallels_row()
    {
        var opened = new List<InlineRef>();
        var node = ReadingStudyPanel.ParallelsTab(
            new[] { "other" }, new[] { "Other" }, 0, _ => { },
            "parallel", "ru", "Xxzz 9:9; Пс 22:2", false, opened.Add);

        var root = new UIRoot();
        root.Mount(node);
        var plain = Walk(root.RootElement).Where(e => HasClass(e, "sb-xref-plain")).ToList();
        var labels = Walk(root.RootElement).Where(e => HasClass(e, "sb-xref-ref-text")).ToList();

        // The known reference is still a clickable label; the unknown one survives as text.
        Assert.Single(labels);
        Assert.NotEmpty(plain);
        Assert.Contains(plain, e => e.TextContent.Contains("Xxzz 9:9", StringComparison.Ordinal));

        root.Input.DispatchClick(labels[0]);
        Assert.Equal(new[] { new InlineRef("PSA", 22, 2) }, opened);
    }

    private static Element MountedText(string text)
    {
        var node = new Div();
        node.Children.Add(new AwAUI.UI.Text(text));
        var root = new UIRoot();
        root.Mount(node);
        return Walk(root.RootElement)
            .Where(e => e.TextContent == text)
            .OrderByDescending(Depth)
            .First();
    }

    private static int Depth(Element element)
    {
        int depth = 0;
        for (var current = element.Parent; current is not null; current = current.Parent)
        {
            depth++;
        }
        return depth;
    }

    private static bool HasClass(Element element, string name) =>
        element.ClassName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(name, StringComparer.Ordinal);

    private static IEnumerable<Element> Walk(Element element)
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
}
