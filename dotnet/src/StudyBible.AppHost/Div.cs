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
            OnKeyDown ??= KeyActivate;
        }
        base.Diff(oldNode, element);
    }

    private static void KeyActivate(KeyEvent ev)
    {
        if (ev.IsRepeat || ev.Key is not ("Enter" or " ")) return;
        ev.PreventDefault();
        Element? el = ev.CurrentTarget;
        if (el?.Root is { } root) root.Input.Activate(el);
    }
}
