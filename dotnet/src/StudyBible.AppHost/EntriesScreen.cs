using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// «Записи» (Stage 4 M3; oracle: apps/studybible-flutter/lib/screens/bookmarks_screen.dart —
// «Закладки и теги»): notes with a search field on top, then the highlight batches of one
// gesture, then the bookmarks, everything grouped by module and newest first inside. The tag
// chips filter the whole page to the verses carrying the tag. A row opens its verse in the
// translation the record was written in; the delete control tombstones the record. Free notes
// (no verse anchor) are created and edited here; verse notes open in the reader's own editor.
internal sealed class EntriesScreen : Component
{
    private string _search = string.Empty;
    private string? _tag;
    private readonly State<int> _tick = new(0);
    // Free-note editor overlay state (oracle _noteDialog of the bookmarks screen).
    private bool _editorOpen;
    private string _editorId = string.Empty;
    private string _editorTitle = string.Empty;
    private string _editorBody = string.Empty;

    protected override Node Build()
    {
        Router router = this.UseRouter();
        _ = AppSettings.SettingsRevision.Value;
        _ = _tick.Value;
        var page = new Div { Class = "sb-page" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.EntriesName, AppSettings.Book.Value,
                AppSettings.Translation.Value, AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("Записи", "Entries"),
            Localization.Tr("Закладки, выделения, заметки и теги", "Bookmarks, highlights, notes and tags")));

        if (ReaderSession.Failure is { } failure)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children = { new Text(failure) { Class = "sb-muted" } },
            });
            return page;
        }

        var services = ReaderSession.Services;
        var notes = services.UserEntriesOf(UserKind.Note);
        var marks = UserEntries.OracleOrder(services.UserEntriesOf(UserKind.Mark));
        var highlights = UserEntries.OracleOrder(services.UserEntriesOf(UserKind.Highlight));
        var tagEntries = services.UserEntriesOf(UserKind.Tag);

        // Tag chips (oracle: the chips hide while the search carries text).
        var byTag = new Dictionary<string, List<UserEntry>>(StringComparer.Ordinal);
        foreach (var entry in tagEntries)
        {
            foreach (string name in UserEntries.TagNames(entry.Text))
            {
                if (!byTag.TryGetValue(name, out var tagged))
                {
                    tagged = new List<UserEntry>();
                    byTag[name] = tagged;
                }
                tagged.Add(entry);
            }
        }
        if (_tag is not null && !byTag.ContainsKey(_tag))
        {
            _tag = null;
        }

        page.Children.Add(new TextBox
        {
            Text = _search,
            Watermark = Localization.Tr("Поиск по заметкам…", "Search notes…"),
            AriaLabel = Localization.Tr("Поиск по заметкам", "Search notes"),
            Style = "min-width:220px;",
            TextChanged = value =>
            {
                _search = value ?? string.Empty;
                _tick.Value = _tick.Value + 1;
            },
        });

        string query = _search.Trim();
        if (query.Length == 0 && byTag.Count > 0)
        {
            var chips = new Div { Class = "sb-chips" };
            chips.Children.Add(TagChip(null, Localization.Tr("Все", "All")));
            foreach (string name in byTag.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                chips.Children.Add(TagChip(name, "#" + name));
            }
            page.Children.Add(chips);
        }

        var list = new Div { Style = "display:flex;flex-direction:column;gap:2px;" };
        if (query.Length == 0 && _tag is null)
        {
            // Oracle order of the plain view: notes, highlights, bookmarks.
            list.Children.Add(SectionHeader(Localization.Tr("Заметки", "Notes")));
            list.Children.Add(AddNoteRow());
            var orderedNotes = notes.OrderBy(n => n.Module, StringComparer.Ordinal)
                .ThenByDescending(n => n.Created).ToList();
            if (orderedNotes.Count == 0)
            {
                list.Children.Add(EmptyLine(Localization.Tr("Заметок пока нет", "No notes yet")));
            }
            string moduleGroup = "\u0001";
            foreach (var entry in orderedNotes)
            {
                if (!string.Equals(entry.Module, moduleGroup, StringComparison.Ordinal))
                {
                    moduleGroup = entry.Module;
                    list.Children.Add(ModuleHeader(services, entry.Module));
                }
                list.Children.Add(NoteRow(router, services, entry));
            }

            list.Children.Add(SectionHeader(Localization.Tr("Выделения", "Highlights")));
            var batches = UserEntries.HighlightBatches(highlights);
            if (batches.Count == 0)
            {
                list.Children.Add(EmptyLine(Localization.Tr("Выделений пока нет", "No highlights yet")));
            }
            foreach (var batch in batches)
            {
                list.Children.Add(HighlightRow(router, services, batch));
            }

            list.Children.Add(SectionHeader(Localization.Tr("Закладки", "Bookmarks")));
            if (marks.Count == 0)
            {
                list.Children.Add(EmptyLine(Localization.Tr("Закладок пока нет", "No bookmarks yet")));
            }
            foreach (var entry in marks)
            {
                list.Children.Add(EntryRow(router, services, entry, Localization.Tr("Закладка", "Bookmark")));
            }
        }
        else if (query.Length == 0 && _tag is { } tag)
        {
            list.Children.Add(SectionHeader("#" + tag));
            foreach (var entry in byTag[tag])
            {
                list.Children.Add(EntryRow(router, services, entry, entry.Text));
            }
        }
        else
        {
            // Oracle: the search covers title and body of the notes, case-insensitive.
            var hits = notes.Where(n =>
            {
                var (title, body) = UserEntries.SplitNote(n.Text);
                return title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || body.Contains(query, StringComparison.OrdinalIgnoreCase);
            }).OrderByDescending(n => n.Updated).ToList();
            list.Children.Add(SectionHeader(Localization.Tr("Заметки: ", "Notes: ") + hits.Count.ToString(CultureInfo.InvariantCulture)));
            if (hits.Count == 0)
            {
                list.Children.Add(EmptyLine(Localization.Tr("Ничего не нашлось", "Nothing found")));
            }
            foreach (var entry in hits)
            {
                list.Children.Add(NoteRow(router, services, entry));
            }
        }
        page.Children.Add(list);
        page.Children.Add(BuildFreeNoteEditor());
        return page;
    }

    private Node TagChip(string? tag, string label)
    {
        bool on = tag is null ? _tag is null : string.Equals(_tag, tag, StringComparison.Ordinal);
        return new Div
        {
            Class = on ? "sb-chip active" : "sb-chip",
            Style = on ? "border-color:var(--sb-accent);color:var(--sb-accent);" : string.Empty,
            Children = new NodeList { new Text(label) },
            OnClick = _ =>
            {
                _tag = tag;
                _tick.Value = _tick.Value + 1;
            },
        };
    }

    private static Node SectionHeader(string text) => new Div
    {
        Style = "padding:14px 4px 6px;",
        Children = new NodeList { new Text(text) { Class = "sb-card-label" } },
    };

    private static Node ModuleHeader(AppServices services, string module)
    {
        string title = module.Length == 0
            ? Localization.Tr("Свободные заметки", "Free notes")
            : ReaderShell.TranslationTitle(services.Catalog, module);
        if (title.Length == 0)
        {
            return new Div();
        }
        return new Div
        {
            Style = "padding:8px 4px 2px;",
            Children = new NodeList { new Text(title) { Class = "sb-muted", Style = "font-size:11px;font-weight:600;" } },
        };
    }

    private static Node EmptyLine(string text) => new Div
    {
        Style = "padding:8px 4px;",
        Children = new NodeList { new Text(text) { Class = "sb-muted" } },
    };

    // Reference line of an anchored record: «Бт 1:24 · Синодальный», free notes carry no ref.
    private static string RefOf(AppServices services, UserEntry entry)
    {
        if (entry.Book.Length == 0)
        {
            return string.Empty;
        }
        string book = BookShort.Of(entry.Book, ReaderSession.Profile);
        string reference = book + " " + entry.Chapter.ToString(CultureInfo.InvariantCulture);
        if (entry.Verse > 0)
        {
            reference += ":" + entry.Verse.ToString(CultureInfo.InvariantCulture);
        }
        string module = ReaderShell.TranslationTitle(services.Catalog, entry.Module);
        return module.Length > 0 ? reference + " · " + module : reference;
    }

    private static string TimeText(long unixMilliseconds)
    {
        if (unixMilliseconds <= 0)
        {
            return string.Empty;
        }
        var time = DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds).LocalDateTime;
        return time.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    private Node EntryRow(Router router, AppServices services, UserEntry entry, string caption)
    {
        var row = RowShell();
        var lines = TextLines();
        string reference = RefOf(services, entry);
        lines.Children.Add(new Text(reference.Length > 0 ? reference : caption) { Class = "sb-row-title" });
        string subtitle = entry.Context.Length > 0 ? entry.Context : caption;
        lines.Children.Add(new Text(subtitle + " · " + TimeText(entry.Updated)) { Class = "sb-muted" });
        row.Children.Add(lines);
        row.Children.Add(DeleteButton(entry.Id));
        row.Children.Add(new Text("›") { Style = "font-size:15px;color:var(--sb-muted);" });
        row.OnClick = _ => OpenEntry(router, entry);
        return row;
    }

    private Node NoteRow(Router router, AppServices services, UserEntry entry)
    {
        var (title, body) = UserEntries.SplitNote(entry.Text);
        var row = RowShell();
        var lines = TextLines();
        bool free = entry.Book.Length == 0;
        string reference = RefOf(services, entry);
        string heading = title.Length > 0 ? title
            : free ? (body.Length > 40 ? body.Substring(0, 40) : body)
            : reference;
        lines.Children.Add(new Text(heading) { Class = "sb-row-title" });
        string preview = title.Length > 0 || free ? body : reference;
        if (free && preview.Length > 90)
        {
            preview = preview.Substring(0, 90) + "…";
        }
        lines.Children.Add(new Text((preview.Length > 0 ? preview + " · " : string.Empty) + TimeText(entry.Updated)) { Class = "sb-muted" });
        row.Children.Add(lines);
        row.Children.Add(DeleteButton(entry.Id));
        row.Children.Add(new Text("›") { Style = "font-size:15px;color:var(--sb-muted);" });
        row.OnClick = _ =>
        {
            if (free)
            {
                OpenFreeNoteEditor(entry);
            }
            else
            {
                OpenEntry(router, entry);
            }
        };
        return row;
    }

    private Node HighlightRow(Router router, AppServices services, List<UserEntry> batch)
    {
        var first = batch[0];
        var row = RowShell();
        // Colour swatch of the batch ahead of the text lines.
        row.Children.Add(new Div
        {
            Style = "width:14px;height:14px;border-radius:7px;flex-shrink:0;border:1px solid var(--sb-border);"
                + "background-color:" + UserEntries.HighlightHex(first.Text) + ";",
        });
        var lines = TextLines();
        lines.Children.Add(new Text(RefOf(services, first)) { Class = "sb-row-title" });
        string extra = batch.Count > 1
            ? " · " + Localization.Tr("стихов: ", "verses: ") + batch.Count.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        lines.Children.Add(new Text(first.Context + extra + " · " + TimeText(first.Updated)) { Class = "sb-muted" });
        row.Children.Add(lines);
        row.Children.Add(DeleteButton(string.Join(",", batch.Select(e => e.Id))));
        row.Children.Add(new Text("›") { Style = "font-size:15px;color:var(--sb-muted);" });
        row.OnClick = _ => OpenEntry(router, first);
        return row;
    }

    // Oracle: the row opens the verse in the translation of the record; a module that is no
    // longer installed falls back to the current one inside OpenChapterIn, as in history.
    private void OpenEntry(Router router, UserEntry entry)
    {
        if (entry.Book.Length == 0)
        {
            return;
        }
        var opened = ReaderSession.OpenChapterIn(entry.Module, entry.Book, entry.Chapter, entry.Verse > 0 ? entry.Verse : 1);
        _ = router.GoAsync(StudyBibleRoutes.Reading(opened.Module, opened.Book, opened.Chapter));
    }

    private Node DeleteButton(string ids) => new Div
    {
        Class = "sb-study-action",
        Style = "padding:4px 8px;font-size:12px;",
        AriaLabel = Localization.Tr("Удалить", "Delete"),
        Children = new NodeList { new Text("×") },
        OnClick = ev =>
        {
            ev.StopPropagation();
            foreach (string id in ids.Split(','))
            {
                ReaderSession.Services.RemoveUserEntry(id);
            }
            _tick.Value = _tick.Value + 1;
        },
    };

    private static Div RowShell() => new()
    {
        Style = "display:flex;flex-direction:row;align-items:center;gap:10px;padding:10px 4px;"
            + "border-bottom:1px solid var(--sb-border);cursor:pointer;",
    };

    private static Div TextLines() => new()
    {
        Style = "flex:1;display:flex;flex-direction:column;gap:2px;min-width:0;",
    };

    // ------------------------------------------------------------ free notes (oracle Notes.add/edit)

    private Node AddNoteRow() => new Div
    {
        Style = "display:flex;flex-direction:row;align-items:center;gap:8px;padding:10px 4px;cursor:pointer;",
        Children =
        {
            new Text("+ " + Localization.Tr("Новая заметка", "New note")) { Class = "sb-accent-text" },
        },
        OnClick = _ => OpenFreeNoteEditor(null),
    };

    private void OpenFreeNoteEditor(UserEntry? entry)
    {
        var (title, body) = UserEntries.SplitNote(entry?.Text);
        _editorId = entry?.Id ?? string.Empty;
        _editorTitle = title;
        _editorBody = body;
        _editorOpen = true;
        _tick.Value = _tick.Value + 1;
    }

    private void SaveFreeNote()
    {
        string title = _editorTitle.Trim();
        string body = _editorBody.Trim();
        var services = ReaderSession.Services;
        if (title.Length == 0 && body.Length == 0)
        {
            if (_editorId.Length > 0)
            {
                services.RemoveUserEntry(_editorId);
            }
        }
        else if (_editorId.Length > 0)
        {
            services.UpdateUserEntry(_editorId, UserEntries.JoinNote(title, body));
        }
        else
        {
            // Free note of the oracle: module/book empty, chapter/verse 0, no frag.
            services.AddUserEntry(UserKind.Note, string.Empty, string.Empty, 0, 0,
                UserEntries.JoinNote(title, body), string.Empty);
        }
        _editorOpen = false;
        _tick.Value = _tick.Value + 1;
    }

    private Node BuildFreeNoteEditor()
    {
        if (!_editorOpen)
        {
            return new Div();
        }
        var card = new Div
        {
            Class = "sb-note-card",
            OnClick = ev => ev.StopPropagation(),
            TabIndex = -1,
        };
        card.Children.Add(new Div
        {
            Class = "sb-study-head",
            Children =
            {
                new Text(Localization.Tr("Заметка", "Note")) { Class = "sb-study-ref" },
                new Div
                {
                    Class = "sb-study-close",
                    AriaLabel = Localization.Tr("Закрыть", "Close"),
                    Children = new NodeList { new Text("×") },
                    OnClick = _ =>
                    {
                        _editorOpen = false;
                        _tick.Value = _tick.Value + 1;
                    },
                },
            },
        });
        card.Children.Add(new TextBox
        {
            Text = _editorTitle,
            Watermark = Localization.Tr("Заголовок", "Title"),
            AriaLabel = Localization.Tr("Заголовок заметки", "Note title"),
            TextChanged = value => _editorTitle = value ?? string.Empty,
        });
        card.Children.Add(new TextBox
        {
            Text = _editorBody,
            Watermark = Localization.Tr("Текст заметки…", "Note text…"),
            AriaLabel = Localization.Tr("Текст заметки", "Note text"),
            Class = "sb-note-body",
            AcceptsReturn = true,
            TextChanged = value => _editorBody = value ?? string.Empty,
        });
        var actions = new Div { Class = "sb-note-actions" };
        actions.Children.Add(new Div
        {
            Class = "sb-study-action",
            Children = new NodeList { new Text(Localization.Tr("Отмена", "Cancel")) },
            OnClick = ev =>
            {
                ev.StopPropagation();
                _editorOpen = false;
                _tick.Value = _tick.Value + 1;
            },
        });
        actions.Children.Add(new Div
        {
            Class = "sb-study-action primary",
            Children = new NodeList { new Text(Localization.Tr("Сохранить", "Save")) },
            OnClick = ev =>
            {
                ev.StopPropagation();
                SaveFreeNote();
            },
        });
        card.Children.Add(actions);
        return new Div
        {
            Class = "sb-note-overlay",
            Children = { card },
            TabIndex = -1,
            OnClick = _ =>
            {
                _editorOpen = false;
                _tick.Value = _tick.Value + 1;
            },
        };
    }
}
