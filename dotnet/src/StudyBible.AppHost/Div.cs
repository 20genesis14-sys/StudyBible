using AwAUI.UI;

namespace StudyBible.AppHost;

// App-flavored div: a plain layout box until it carries a click handler; then it also behaves
// like a button for keyboard users — it joins the Tab order (tabindex 0) and Enter/Space
// dispatch the same synthetic click as a pointer or the AT-SPI press action. The stock
// AwAUI div never becomes a tab stop (web semantics: a click handler alone does not make an
// element focusable), which left every clickable card, row and pill unreachable from the
// keyboard even though the accessibility tree exposes them as buttons. Shadowing the name in
// this namespace keeps every existing and future construction site on the interactive path.
internal class Div : ElementNode
{
    protected override Element CreateElement() => new Element("div");

    protected override void Diff(ElementNode? oldNode, Element element)
    {
        if (OnClick is not null)
        {
            TabIndex ??= 0;
            OnKeyDown ??= KeyboardActivation.Handle;
        }
        base.Diff(oldNode, element);
    }
}

// Keyboard activation shared by every clickable node flavour (div cards, text spans, note
// markers). The guard is the whole point of the review fix: keydown bubbles, so a handler
// attached to an ancestor card fires for keys meant for a nested input or a nested button.
// Only the element the key was dispatched to — the focused one — may activate; ancestors
// see Target != CurrentTarget and pass the key through, and PreventDefault runs only when
// the key is actually consumed, so Enter inside a note TextBox still reaches the editing
// default action instead of closing the editor overlay.
internal static class KeyboardActivation
{
    public static void Handle(KeyEvent ev)
    {
        if (ev.IsRepeat || ev.Key is not ("Enter" or " ")) return;
        if (!ReferenceEquals(ev.Target, ev.CurrentTarget)) return;
        ev.PreventDefault();
        if (ev.CurrentTarget is { } el && el.Root is { } root) root.Input.Activate(el);
    }

    // One-liner for clickable Text / Span / surface nodes: tabindex 0 plus the guarded
    // activation, mirroring what the app Div wires automatically.
    public static T Enable<T>(T node) where T : ElementNode
    {
        node.TabIndex ??= 0;
        node.OnKeyDown ??= Handle;
        return node;
    }
}
