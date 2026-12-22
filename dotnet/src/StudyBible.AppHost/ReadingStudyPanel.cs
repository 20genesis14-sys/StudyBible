using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Study panel of the reading screen (Stage 3 M5): the tabs, the footnote cards, the Parallels
// block and the selection bubble as plain node builders. The screen owns the state and the
// callbacks; this file only turns values into nodes, so every string goes through
// Localization.Tr and every size through the --sb-* stylesheet.
internal static class ReadingStudyPanel
{
    /// <summary>Tab keys of the panel, in the order the design lists them.</summary>
    public const int VerseTabIndex = 0;
    public const int NotesTabIndex = 1;
    public const int ParallelsTabIndex = 2;
    public const int CommentaryTabIndex = 3;

    /// <summary>Highlight colours of the selection bubble — the oracle table (state.dart kHighlightColors).</summary>
    public static IReadOnlyList<string> SwatchColors { get; } =
        UserEntries.HighlightColors.Select(c => c.Hex).ToArray();

    /// <summary>40x4 grab handle at the top of the sheet.</summary>
    public static Node Handle() => new Div
    {
        Class = "sb-study-handle-wrap",
        Children = new NodeList { new Div { Class = "sb-study-handle" } },
    };

    /// <summary>Panel head: the verse reference and the close button.</summary>
    public static Node Head(string reference, Action close) => new Div
    {
        Class = "sb-study-head",
        Children =
        {
            new Text(reference) { Class = "sb-study-ref" },
            new Div
            {
                Class = "sb-study-close",
                AriaLabel = Localization.Tr("Закрыть", "Close"),
                Children = new NodeList { new Text("×") },
                OnClick = _ => close(),
            },
        },
    };

    /// <summary>The four tabs of the panel on a row of their own under the head.</summary>
    public static Node Tabs(int selectedTab, Action<int> tabChanged) => new Div
    {
        Class = "sb-study-tabs",
        Children =
        {
            new TabStrip
            {
                Items = new[]
                {
                    new TabStripItem(Localization.Tr("Стих", "Verse"), Key: "verse"),
                    new TabStripItem(Localization.Tr("Сноски", "Footnotes"), Key: "notes"),
                    new TabStripItem(Localization.Tr("Параллели", "Parallels"), Key: "parallels"),
                    new TabStripItem(Localization.Tr("Комментарий", "Commentary"), Key: "commentary"),
                },
                SelectedIndex = selectedTab,
                SelectedIndexChanged = index => tabChanged(index),
            },
        },
    };

    /// <summary>Verse tab: the reference, the verse text and the verse actions.</summary>
    public static Node VerseTab(string reference, string text, double fontScale, Action copy, Action share,
        Action note, Action color, string notice, Action? bookmark = null, bool bookmarked = false)
    {
        var body = new Div
        {
            Class = "sb-study-body",
            Children =
            {
                new Text(reference) { Class = "sb-study-ref-link" },
                new Text(text) { Class = "sb-study-verse", Style = "font-size:" + Pixels(19 * fontScale) + ";line-height:1.5;" },
                new Div
                {
                    Class = "sb-study-actions",
                    Children =
                    {
                        Action(Localization.Tr("Копировать", "Copy"), copy),
                        Action(Localization.Tr("Поделиться", "Share"), share),
                        Action(Localization.Tr("Заметка", "Note"), note),
                        Action(Localization.Tr("Цвет", "Color"), color),
                        Action(bookmarked
                            ? Localization.Tr("Убрать закладку", "Remove bookmark")
                            : Localization.Tr("Закладка", "Bookmark"), bookmark ?? (() => { })),
                    },
                },
            },
        };
        if (notice.Length > 0)
        {
            body.Children.Add(new Text(notice) { Class = "sb-muted" });
        }
        return body;
    }

    /// <summary>Footnote tab: one card per note with its badge and the note text.</summary>
    public static Node NotesTab(IReadOnlyList<StudyNote> notes, double fontScale)
    {
        var body = new Div { Class = "sb-study-body" };
        if (notes.Count == 0)
        {
            body.Children.Add(Empty(Localization.Tr("У этого стиха нет сносок", "This verse carries no footnotes")));
            return body;
        }
        foreach (var note in notes)
        {
            body.Children.Add(NoteCard(note, fontScale));
        }
        return body;
    }

    private static Node NoteCard(StudyNote note, double fontScale)
    {
        var card = new Div
        {
            Class = "sb-study-card",
            Children =
            {
                new Div
                {
                    Class = "sb-note-head",
                    Children =
                    {
                        new Div
                        {
                            Class = "sb-note-badge",
                            Children = new NodeList { new Text(note.Badge) },
                        },
                        new Text(note.IsXref
                            ? Localization.Tr("Ссылка", "Reference")
                            : Localization.Tr("Сноска", "Footnote"))
                        {
                            Class = "sb-note-kind",
                        },
                    },
                },
                new Div
                {
                    Class = "sb-note-text",
                    Style = "font-size:" + Pixels(15 * fontScale) + ";",
                    Children = NoteText(note.Text),
                },
            },
        };
        return card;
    }

    /// <summary>
    /// Note body as one node: AwAUI 0.2.26 lays the children of a block container out one per
    /// line instead of flowing them inline, so a note split into reference spans would break
    /// after every reference. The reference scanner still serves the Parallels tab, where the
    /// cross-reference labels of the consensus layer are localized through it.
    /// </summary>
    public static NodeList NoteText(string text) => new() { new Text(text) };

    /// <summary>Parallels tab: the module picker, the parallel verse text and the cross references.</summary>
    public static Node ParallelsTab(IReadOnlyList<string> moduleIds, IReadOnlyList<string> moduleTitles, int selectedIndex,
        Action<int> moduleChanged, string parallelText, string parallelLanguage, string xrefs, bool busy)
    {
        var body = new Div { Class = "sb-study-body" };
        if (moduleIds.Count == 0)
        {
            body.Children.Add(Empty(Localization.Tr(
                "Других переводов нет: добавьте модуль в библиотеку",
                "No other translations installed: add a module in the library")));
        }
        else
        {
            body.Children.Add(new Div
            {
                Class = "sb-study-picker",
                Children =
                {
                    new Text(Localization.Tr("Перевод", "Translation")) { Class = "sb-card-label" },
                    new ComboBox
                    {
                        ItemsSource = new List<string>(moduleIds),
                        ItemText = item => item is string id ? Title(moduleTitles, moduleIds, id) : string.Empty,
                        SelectedIndex = selectedIndex,
                        SelectedIndexChanged = index => moduleChanged(index),
                    },
                },
            });
        }
        if (busy)
        {
            body.Children.Add(new Text(Localization.Tr("Загрузка…", "Loading…")) { Class = "sb-muted" });
            return body;
        }
        if (parallelText.Length > 0)
        {
            body.Children.Add(new Div
            {
                Class = "sb-study-card",
                Children =
                {
                    new Text(parallelLanguage.Length > 0
                        ? Localization.Tr("Параллельный стих", "Parallel verse") + " · " + parallelLanguage
                        : Localization.Tr("Параллельный стих", "Parallel verse"))
                    {
                        Class = "sb-card-label",
                    },
                    new Text(parallelText) { Class = "sb-study-parallel" },
                },
            });
        }
        else if (moduleIds.Count > 0)
        {
            body.Children.Add(Empty(Localization.Tr(
                "В этом переводе стиха нет",
                "This verse is missing from that translation")));
        }
        if (xrefs.Length > 0)
        {
            body.Children.Add(new Div
            {
                Class = "sb-study-card",
                Children =
                {
                    new Text(Localization.Tr("Параллельные места", "Cross references")) { Class = "sb-card-label" },
                    new Text(xrefs) { Class = "sb-study-xrefs" },
                },
            });
        }
        return body;
    }

    /// <summary>Commentary tab: Stage 3 ships no commentary layer, so it says so.</summary>
    public static Node CommentaryTab() => new Div
    {
        Class = "sb-study-body",
        Children = new NodeList
        {
            Empty(Localization.Tr(
                "Слой комментариев не подключён",
                "The commentary layer is not wired up")),
        },
    };

    /// <summary>Selection bubble: the oracle highlight colours and the verse actions.</summary>
    public static Node SelectionBubble(int color, Action<int> colorChanged, Action note, Action copy, Action delete, Action bookmark) =>
        new Div
        {
            Class = "sb-sel-popup",
            Children =
            {
                new Div
                {
                    Class = "sb-sel-colors",
                    Children = Swatches(color, colorChanged),
                },
                new Div
                {
                    Class = "sb-sel-actions",
                    Children =
                    {
                        Action(Localization.Tr("Заметка", "Note"), note),
                        Action(Localization.Tr("Закладка", "Bookmark"), bookmark),
                        Action(Localization.Tr("Копировать", "Copy"), copy),
                        Action(Localization.Tr("Удалить", "Delete"), delete),
                    },
                },
            },
        };

    private static NodeList Swatches(int color, Action<int> colorChanged)
    {
        var nodes = new NodeList();
        for (int i = 0; i < SwatchColors.Count; i++)
        {
            int index = i;
            nodes.Add(new Div
            {
                Class = i == color ? "sb-sel-swatch on" : "sb-sel-swatch",
                Style = "background-color:" + SwatchColors[i] + ";",
                AriaLabel = Localization.Tr("Цвет ", "Colour ") + (i + 1).ToString(CultureInfo.InvariantCulture),
                OnClick = _ => colorChanged(index),
            });
        }
        return nodes;
    }

    private static Node Action(string label, Action clicked) => new Div
    {
        Class = "sb-study-action",
        Children = new NodeList { new Text(label) },
        OnClick = _ => clicked(),
    };

    private static Text Empty(string text) => new(text) { Class = "sb-muted" };

    private static string Title(IReadOnlyList<string> titles, IReadOnlyList<string> ids, string id)
    {
        for (int i = 0; i < ids.Count; i++)
        {
            if (string.Equals(ids[i], id, StringComparison.Ordinal))
            {
                return titles[i];
            }
        }
        return id;
    }

    private static string Pixels(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture) + "px";
}
