using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.UI;
using Xunit;
using AppDiv = StudyBible.AppHost.Div;

namespace StudyBible.Tests;

// Keyboard activation of the clickable nodes (a11y D2 review): keydown bubbles, so the
// activation guard must fire only for the focused element itself — Enter inside a note
// editor TextBox must neither close the editor overlay nor lose its editing default,
// and a nested button must not drag its clickable row along. Overlay/backdrop divs carry
// tabindex -1 and never enter the Tab order.
public class KeyboardActivationTests
{
    private static RawKeyEvent Enter() => new(RawKeyEventType.Down, PhysicalKey.Enter, KeyModifiers.None, false, 0, TimeSpan.Zero);
    private static RawKeyEvent Space() => new(RawKeyEventType.Down, PhysicalKey.Space, KeyModifiers.None, false, 0, TimeSpan.Zero);
    private static RawKeyEvent Tab() => new(RawKeyEventType.Down, PhysicalKey.Tab, KeyModifiers.None, false, 0, TimeSpan.Zero);

    private static IEnumerable<Element> Walk(Element root)
    {
        yield return root;
        foreach (var child in root.Children.ToList())
        {
            foreach (var inner in Walk(child)) yield return inner;
        }
    }

    [Fact]
    public void Enter_inside_a_textbox_does_not_activate_the_card_or_the_overlay()
    {
        int cardClicks = 0;
        int overlayClicks = 0;
        var input = new TextBox { AcceptsReturn = true };
        var card = new AppDiv
        {
            Children = { input },
            OnClick = ev => { ev.StopPropagation(); cardClicks++; },
            TabIndex = -1,
        };
        var overlay = new AppDiv
        {
            Children = { card },
            OnClick = _ => overlayClicks++,
            TabIndex = -1,
        };
        var root = new UIRoot();
        root.Mount(overlay);

        var inputElement = Walk(root.RootElement).OfType<InputElement>().Single();
        Assert.True(root.FocusManager.Focus(inputElement));
        root.Input.DispatchKey(Enter());

        Assert.Equal(0, cardClicks);
        Assert.Equal(0, overlayClicks);
    }

    [Fact]
    public void Enter_on_a_nested_button_activates_only_the_button_not_the_row()
    {
        int row = 0;
        int del = 0;
        var delete = new AppDiv
        {
            AriaLabel = "delete",
            OnClick = ev => { ev.StopPropagation(); del++; },
        };
        delete.Children.Add("x");
        var rowNode = new AppDiv
        {
            Children = { delete },
            OnClick = _ => row++,
        };
        var root = new UIRoot();
        root.Mount(rowNode);

        var deleteElement = Walk(root.RootElement).First(e => e.GetAttribute("aria-label") == "delete");
        Assert.True(root.FocusManager.Focus(deleteElement));
        root.Input.DispatchKey(Enter());

        Assert.Equal(1, del);
        Assert.Equal(0, row);
    }

    [Fact]
    public void Enter_on_the_row_itself_still_activates_the_row()
    {
        int row = 0;
        var rowNode = new AppDiv { OnClick = _ => row++ };
        rowNode.Children.Add("row text");
        var root = new UIRoot();
        root.Mount(rowNode);

        var rowElement = Walk(root.RootElement).First(e => e.IsTabStop && e.Children.Any());
        Assert.True(root.FocusManager.Focus(rowElement));
        root.Input.DispatchKey(Space());

        Assert.Equal(1, row);
    }

    [Fact]
    public void Clickable_divs_are_tab_stops_and_minus_one_overlays_are_not()
    {
        int clicks = 0;
        var overlay = new AppDiv
        {
            OnClick = _ => clicks++,
            TabIndex = -1,
            Children =
            {
                new AppDiv { AriaLabel = "action", OnClick = _ => clicks++ },
            },
        };
        var root = new UIRoot();
        root.Mount(overlay);

        var elements = Walk(root.RootElement).ToList();
        var overlayElement = elements.First(e => e.IsFocusable && (e.TabIndex ?? 0) < 0);
        var actionElement = elements.First(e => e.GetAttribute("aria-label") == "action");

        Assert.False(overlayElement.IsTabStop);
        Assert.True(actionElement.IsTabStop);

        // Tab from nothing lands on the action, never on the overlay.
        Assert.True(root.FocusManager.MoveFocus());
        Assert.True(ReferenceEquals(root.FocusManager.FocusedElement, actionElement));
    }

    [Fact]
    public void Clickable_text_spans_enabled_for_keyboard_activate_on_enter()
    {
        int frag = 0;
        var span = StudyBible.AppHost.KeyboardActivation.Enable(new Text("highlighted")
        {
            OnClick = _ => frag++,
        });
        var host = new AppDiv { Children = { span } };
        var root = new UIRoot();
        root.Mount(host);

        var spanElement = Walk(root.RootElement).First(e => e.IsFocusable && e.Tag == "text");
        Assert.True(spanElement.IsTabStop);
        Assert.True(root.FocusManager.Focus(spanElement));
        root.Input.DispatchKey(Enter());
        Assert.Equal(1, frag);
    }

    [Fact]
    public void Plain_divs_without_click_never_become_tab_stops()
    {
        var host = new AppDiv { Children = { new AppDiv(), new Text("plain") } };
        var root = new UIRoot();
        root.Mount(host);
        Assert.DoesNotContain(Walk(root.RootElement), e => e.IsTabStop);
    }

    [Fact]
    public void Footnote_reference_spans_are_tab_stops_and_activate_from_the_keyboard()
    {
        StudyBible.Core.InlineRef? opened = null;
        var nodes = StudyBible.AppHost.ReadingStudyPanel.NoteText("толкование см. Быт 1:1 и далее", r => opened = r);
        var host = new AppDiv { Children = nodes };
        var root = new UIRoot();
        root.Mount(host);

        var link = Walk(root.RootElement).First(e => e.Tag == "span" && e.GetAttribute("class")?.Contains("sb-note-ref") == true);
        Assert.True(link.IsTabStop);
        Assert.True(root.FocusManager.Focus(link));
        root.Input.DispatchKey(Enter());
        Assert.Equal(new StudyBible.Core.InlineRef("GEN", 1, 1), opened);
    }

    [Fact]
    public void Footnote_reference_inside_a_clickable_panel_does_not_activate_the_panel()
    {
        StudyBible.Core.InlineRef? opened = null;
        int panel = 0;
        var nodes = StudyBible.AppHost.ReadingStudyPanel.NoteText("см. Пс 22:2", r => opened = r);
        var panelNode = new AppDiv
        {
            OnClick = _ => panel++,
            TabIndex = -1,
            Children = nodes,
        };
        var root = new UIRoot();
        root.Mount(panelNode);

        var link = Walk(root.RootElement).First(e => e.Tag == "span" && e.GetAttribute("class")?.Contains("sb-note-ref") == true);
        Assert.True(root.FocusManager.Focus(link));
        root.Input.DispatchKey(Space());
        Assert.NotNull(opened);
        Assert.Equal(0, panel);
    }
}
