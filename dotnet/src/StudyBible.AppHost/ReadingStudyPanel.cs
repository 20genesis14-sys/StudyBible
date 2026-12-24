using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls;
using AwAUI.UI;
using StudyBible.UI.AwAUI;
using InlineRef = StudyBible.Core.InlineRef;
using InlineRefs = StudyBible.Core.InlineRefs;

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
    public static Node NotesTab(IReadOnlyList<StudyNote> notes, double fontScale, int selectedIndex = -1,
        Action<InlineRef>? openRef = null)
    {
        var body = new Div { Class = "sb-study-body" };
        if (notes.Count == 0)
        {
            body.Children.Add(Empty(Localization.Tr("У этого стиха нет сносок", "This verse carries no footnotes")));
            return body;
        }
        for (int i = 0; i < notes.Count; i++)
        {
            body.Children.Add(NoteCard(notes[i], fontScale, i == selectedIndex, openRef));
        }
        return body;
    }

    private static Node NoteCard(StudyNote note, double fontScale, bool selected, Action<InlineRef>? openRef)
    {
        var card = new Div
        {
            Class = selected ? "sb-study-card selected-note" : "sb-study-card",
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
                    Children = NoteText(note.Text, openRef),
                },
            },
        };
        return card;
    }

    /// <summary>
    /// Note body as inline text: references keep their positions in the sentence, carry the
    /// reference tint and navigate through <paramref name="openRef"/> when the screen supplies it.
    /// </summary>
    public static NodeList NoteText(string text, Action<InlineRef>? openRef = null) => RefText(text, "sb-note-ref", openRef);

    // Inline reference flow shared by footnote bodies and the cross-reference card: plain pieces
    // stay plain spans, every InlineRefs match becomes its own hit-tested span.
    private static NodeList RefText(string text, string referenceClass, Action<InlineRef>? openRef)
    {
        var nodes = new NodeList();
        var refs = InlineRefs.FindRefs(text);
        if (refs.Count == 0)
        {
            nodes.Add(new Span(text));
            return nodes;
        }
        int cursor = 0;
        foreach (var match in refs)
        {
            if (match.Start > cursor)
            {
                nodes.Add(new Span(text.Substring(cursor, match.Start - cursor)));
            }
            string label = text.Substring(match.Start, match.End - match.Start);
            var reference = match.Ref;
            // KeyboardActivation: the note body has no clickable wrapper, so without tabindex
            // and the guarded Enter/Space activation these links were mouse-only.
            nodes.Add(KeyboardActivation.Enable(new Span(label)
            {
                Class = referenceClass,
                OnClick = ev =>
                {
                    ev.StopPropagation();
                    ev.PreventDefault();
                    openRef?.Invoke(reference);
                },
            }));
            cursor = match.End;
        }
        if (cursor < text.Length)
        {
            nodes.Add(new Span(text.Substring(cursor)));
        }
        return nodes;
    }

    // Cross references as a wrapping row of real text elements. Inline-span hit testing is exact
    // on the desktop, but Android's density-scaled hit test misses tiny inline spans; every label
    // here keeps its own box, so touch hits the same target the user sees.
    private static Node XrefFlow(string text, Action<InlineRef>? openRef)
    {
        var flow = new Div { Class = "sb-study-xrefs" };
        var refs = InlineRefs.FindRefs(text);
        if (refs.Count == 0)
        {
            flow.Children.Add(new Text(text));
            return flow;
        }
        // Unrecognized pieces keep their own plain boxes: a reference the scanner does not
        // know (an abbreviation missing from InlineRefs) still shows as text instead of
        // vanishing from the card.
        int cursor = 0;
        foreach (var match in refs)
        {
            if (match.Start > cursor)
            {
                AddPlain(flow, text.Substring(cursor, match.Start - cursor));
            }
            string label = text.Substring(match.Start, match.End - match.Start);
            int end = match.End;
            if (end < text.Length && text[end] == ';')
            {
                label += ";";
                end++;
            }
            var reference = match.Ref;
            var labelNode = new Span(label)
            {
                Class = "sb-xref-ref-text",
                OnClick = ev =>
                {
                    ev.StopPropagation();
                    ev.PreventDefault();
                    openRef?.Invoke(reference);
                },
            };
            flow.Children.Add(new Div
            {
                Class = "sb-xref-ref",
                Children = new NodeList { labelNode },
                OnClick = ev =>
                {
                    ev.PreventDefault();
                    openRef?.Invoke(reference);
                },
            });
            cursor = end;
        }
        if (cursor < text.Length)
        {
            AddPlain(flow, text.Substring(cursor));
        }
        return flow;
    }

    // One unrecognized piece of the cross-reference row as a plain box of the same flex row.
    private static void AddPlain(Div flow, string piece)
    {
        var trimmed = piece.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }
        flow.Children.Add(new Div
        {
            Class = "sb-xref-plain",
            Children = new NodeList { new Span(trimmed) },
        });
    }

    /// <summary>Parallels tab: the module picker, the parallel verse text and the cross references.</summary>
    public static Node ParallelsTab(IReadOnlyList<string> moduleIds, IReadOnlyList<string> moduleTitles, int selectedIndex,
        Action<int> moduleChanged, string parallelText, string parallelLanguage, string xrefs, bool busy,
        Action<InlineRef>? openRef = null)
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
                    XrefFlow(xrefs, openRef),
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

    private static Node Action(string label, Action clicked)
    {
        var text = new Text(label)
        {
            OnClick = ev =>
            {
                ev.StopPropagation();
                clicked();
            },
        };
        return new Div
        {
            Class = "sb-study-action",
            Children = new NodeList { text },
            OnClick = _ => clicked(),
        };
    }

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
