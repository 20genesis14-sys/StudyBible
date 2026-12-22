using System;
using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Home (Stage 3 M3): real reading position and the installed translations. The Continue card
// resumes the last chapter stored in the settings, the translations block switches the active
// translation, and the tool tiles lead to Search, History, Modules and Settings. The search
// row opens the search screen, as the oracle's _searchField does.
internal sealed class HomeScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        var page = new Div { Class = "sb-page" };
        page.Children.Add(new Div
        {
            Class = "sb-topbar",
            Children =
            {
                // Oracle home_screen _searchField: the row is a tap target that opens the
                // search screen — on a phone it is the main entrance into search, because
                // the narrow bottom navigation carries no Search item (oracle main.dart _items).
                new Div
                {
                    Class = "sb-search",
                    Style = "cursor:pointer;",
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Поиск по Библии", "Search the Bible")) { Class = "sb-search-text" },
                    },
                    OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.SearchPath); },
                },
                ScreenChrome.SettingsButton(router, Localization.Tr("Настройки", "Settings")),
            },
        });

        if (ReaderSession.Failure is { } failure)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children =
                {
                    new Text(Localization.Tr("Данные недоступны", "Data unavailable")) { Class = "sb-card-label" },
                    new Text(failure) { Class = "sb-muted" },
                },
            });
            return page;
        }

        // The cells mirror the stored position; reading them here subscribes Home to a
        // translation switch or a chapter open that happened on another screen.
        string translation = AppSettings.Translation.Value;
        string book = AppSettings.Book.Value;
        int chapter = AppSettings.Chapter.Value;
        var state = ReaderSession.State;
        page.Children.Add(ContinueCard(router, state, translation, book, chapter));
        page.Children.Add(PlanCard(router));
        if (DailyCard(router) is { } dailyCard)
        {
            page.Children.Add(dailyCard);
        }
        if (HistoryCard(router) is { } historyCard)
        {
            page.Children.Add(historyCard);
        }
        // Oracle home_screen: the «Закладки» entry beside the reading tools opens the
        // bookmarks/tags screen; ours is the combined entries screen of M3.
        page.Children.Add(new Div
        {
            Class = "sb-card",
            OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.EntriesPath); },
            Children =
            {
                new Text(Localization.Tr("Записи", "Entries")) { Class = "sb-card-label" },
                new Text(Localization.Tr("Закладки, выделения, заметки и теги",
                    "Bookmarks, highlights, notes and tags")) { Class = "sb-row-title" },
            },
        });
        page.Children.Add(TranslationsCard(state, translation));
        page.Children.Add(ToolsCard(router));
        return page;
    }

    private static Node ContinueCard(Router router, ReaderShellState state, string moduleId, string book,
        int chapter)
    {
        var position = state.Position;
        if (moduleId.Length == 0)
        {
            return new Div
            {
                Class = "sb-card",
                Children =
                {
                    new Text(Localization.Tr("Продолжить чтение", "Continue reading")) { Class = "sb-card-label" },
                    new Text(Localization.Tr("Установите модули в папке modules.", "No modules in the modules directory."))
                    { Class = "sb-muted" },
                },
            };
        }
        var module = state.ActiveModule;
        string title = ReaderShell.TranslationTitle(ReaderSession.Services.Catalog, moduleId);
        string bookName = ReaderShell.BookName(module, book, ReaderSession.Profile);
        string chapterText = chapter.ToString(CultureInfo.InvariantCulture);
        return new Div
        {
            Class = "sb-card sb-continue",
            OnClick = ev =>
            {
                var opened = ReaderSession.OpenChapter(book, chapter, position.Verse);
                _ = router.GoAsync(StudyBibleRoutes.Reading(moduleId, opened.Book, opened.Chapter));
            },
            Children =
            {
                new Div
                {
                    Class = "sb-play",
                    Children = new NodeList { ScreenChrome.PlayGlyph() },
                },
                new Div
                {
                    Class = "sb-continue-text",
                    Children =
                    {
                        new Text(Localization.Tr("Продолжить чтение", "Continue reading")) { Class = "sb-card-label" },
                        new Text(title) { Class = "sb-continue-title" },
                        new Text(bookName + " " + chapterText) { Class = "sb-muted" },
                    },
                },
            },
        };
    }

    // «Сегодня по плану» (OQ 94, oracle: flutter home_screen.dart _planCard): the active
    // plan's title, the calendar day of the plan and today's passages. The tap opens the
    // reading plan screen, as the Flutter card pushes PlanScreen; without a plan that screen
    // shows the plan picker, so the card leads there too.
    private static Node PlanCard(Router router)
    {
        var services = ReaderSession.Services;
        bool ru = AppSettings.Language.Value == "ru";
        var card = new Div { Class = "sb-card" };
        card.Children.Add(new Text(Localization.Tr("Сегодня по плану", "Today in the plan")) { Class = "sb-card-label" });
        var plan = services.ActivePlan();
        card.OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.PlanPath); };
        if (plan is null)
        {
            card.Children.Add(new Text(Localization.Tr("Выберите план чтения", "Choose a reading plan")) { Class = "sb-muted" });
            return card;
        }
        string title = ru || plan.TitleEn.Length == 0 ? plan.Title : plan.TitleEn;
        int index = PlanLibrary.PlanTodayIndex(services.Settings.PlanStart);
        bool started = index >= 0;
        bool done = index >= plan.Days.Count;
        card.Children.Add(new Text(title) { Class = "sb-row-title" });
        if (!started)
        {
            card.Children.Add(new Text(Localization.Tr("План ещё не начался", "The plan has not started yet")) { Class = "sb-muted" });
            return card;
        }
        if (done)
        {
            card.Children.Add(new Text(Localization.Tr("План завершён 🎉", "Plan completed 🎉")) { Class = "sb-muted" });
            return card;
        }
        string dayLine = Localization.Tr("День ", "Day ") + (index + 1).ToString(CultureInfo.InvariantCulture)
            + Localization.Tr(" из ", " of ") + plan.Days.Count.ToString(CultureInfo.InvariantCulture);
        card.Children.Add(new Text(dayLine) { Class = "sb-muted" });
        var today = plan.Days[index];
        if (today.Count == 0)
        {
            return card;
        }
        var module = services.Catalog.Find(services.ReadingModuleId);
        var parts = new System.Text.StringBuilder();
        foreach (var passage in today)
        {
            if (parts.Length > 0)
            {
                parts.Append(" · ");
            }
            parts.Append(ReaderShell.BookAbbr(module, passage.Book, ReaderSession.Profile));
            parts.Append(' ');
            parts.Append(passage.From == passage.To
                ? passage.From.ToString(CultureInfo.InvariantCulture)
                : passage.From.ToString(CultureInfo.InvariantCulture) + "–" + passage.To.ToString(CultureInfo.InvariantCulture));
        }
        card.Children.Add(new Text(parts.ToString()) { Class = "sb-row-title" });
        return card;
    }

    // «Стих дня» (OQ 94, oracle: _dailyCard): the schedule gives only the reference; the
    // verse text is read from the active translation. No schedule entry or no modules —
    // the card hides; a missing verse text shows the reference with an empty-state line.
    private static Node? DailyCard(Router router)
    {
        var services = ReaderSession.Services;
        var daily = services.DailyVerseFor(DateOnly.FromDateTime(DateTime.Now));
        if (daily is null)
        {
            return null;
        }
        string? text = services.VerseTextOfActiveModule(daily.Book, daily.Chapter, daily.Verse);
        var card = new Div { Class = "sb-card" };
        card.Children.Add(new Text(Localization.Tr("Стих дня", "Verse of the day")) { Class = "sb-card-label" });
        if (text is { Length: > 0 })
        {
            card.Children.Add(new Text(text) { Class = "sb-row-title" });
        }
        else
        {
            card.Children.Add(new Text(Localization.Tr("Текст стиха недоступен в активном переводе.",
                "The verse text is unavailable in the active translation.")) { Class = "sb-muted" });
        }
        card.Children.Add(new Text(daily.Ref) { Class = "sb-accent-text" });
        card.OnClick = ev =>
        {
            var opened = ReaderSession.OpenChapter(daily.Book, daily.Chapter, daily.Verse);
            string moduleId = services.ReadingModuleId ?? string.Empty;
            _ = router.GoAsync(StudyBibleRoutes.Reading(moduleId, opened.Book, opened.Chapter));
        };
        return card;
    }

    // «Недавно читали» (OQ 94, oracle: _historyCard): chips of the last chapter openings
    // of userdata.db, newest first; the empty history hides the card. A chip opens the
    // chapter in the reading flow.
    private static Node? HistoryCard(Router router)
    {
        var services = ReaderSession.Services;
        var entries = services.ReadingHistory(6);
        if (entries.Count == 0)
        {
            return null;
        }
        var card = new Div { Class = "sb-card" };
        // Oracle: the "All history" action beside the label opens the full history screen.
        card.Children.Add(new Div
        {
            Style = "display:flex;flex-direction:row;align-items:center;justify-content:space-between;gap:8px;",
            Children =
            {
                new Text(Localization.Tr("Недавно читали", "Recently read")) { Class = "sb-card-label" },
                // Oracle: a TextButton, so the tap target is a full 40px pill, not the glyphs of
                // the label — the same size as the pills of the settings and the plan screens.
                new Div
                {
                    Class = "pill",
                    Style = "min-height:40px;padding:8px 14px;display:flex;align-items:center;"
                        + "justify-content:center;box-sizing:border-box;cursor:pointer;"
                        + "font-size:13px;font-weight:600;",
                    AriaLabel = Localization.Tr("Вся история", "All history"),
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Вся история", "All history"))
                        { Style = "font-size:13px;font-weight:600;color:var(--sb-accent);" },
                    },
                    OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.HistoryPath); },
                },
            },
        });
        var chips = new Div { Class = "sb-chips" };
        var module = services.Catalog.Find(services.ReadingModuleId);
        foreach (var entry in entries)
        {
            string book = entry.Book;
            int chapter = entry.Chapter;
            string label = ReaderShell.BookAbbr(module, book, ReaderSession.Profile) + " "
                + chapter.ToString(CultureInfo.InvariantCulture);
            chips.Children.Add(new Div
            {
                Class = "sb-chip",
                Children = new NodeList { new Text(label) },
                OnClick = ev =>
                {
                    var opened = ReaderSession.OpenChapter(book, chapter);
                    string moduleId = services.ReadingModuleId ?? string.Empty;
                    _ = router.GoAsync(StudyBibleRoutes.Reading(moduleId, opened.Book, opened.Chapter));
                },
            });
        }
        card.Children.Add(chips);
        return card;
    }

    private static Node TranslationsCard(ReaderShellState state, string active)
    {
        var card = new Div { Class = "sb-card" };
        card.Children.Add(new Text(Localization.Tr("Переводы", "Translations")) { Class = "sb-card-label" });
        foreach (var translation in state.Translations)
        {
            string id = translation.Id;
            bool isActive = string.Equals(id, active, System.StringComparison.Ordinal);
            card.Children.Add(new Div
            {
                Class = isActive ? "sb-row sb-translation active" : "sb-row sb-translation",
                Children =
                {
                    new Text(translation.Title) { Class = "sb-row-title" },
                    new Text(translation.Language.ToUpperInvariant()) { Class = "sb-muted" },
                },
                OnClick = ev => { ReaderSession.SelectTranslation(id); },
            });
        }
        return card;
    }

    private static Node ToolsCard(Router router) => new Div
    {
        Class = "sb-card",
        Children =
        {
            new Text(Localization.Tr("Инструменты", "Tools")) { Class = "sb-card-label" },
            new Div
            {
                Class = "sb-tools",
                Children =
                {
                    ToolTile(Localization.Tr("Поиск", "Search"),
                        Localization.Tr("Поиск по тексту", "Search the text"),
                        ev => { _ = router.GoAsync(StudyBibleRoutes.SearchPath); }),
                    ToolTile(Localization.Tr("История", "History"),
                        Localization.Tr("Главы и стихи по всем переводам", "Chapters and verses across translations"),
                        ev => { _ = router.GoAsync(StudyBibleRoutes.HistoryPath); }),
                    ToolTile(Localization.Tr("Модули", "Modules"),
                        Localization.Tr("Установленные модули", "Installed modules"),
                        ev => { _ = router.GoAsync(StudyBibleRoutes.ModulesPath); }),
                    ToolTile(Localization.Tr("Настройки", "Settings"),
                        Localization.Tr("Тема, язык, слои", "Theme, language, layers"),
                        ev => { _ = router.GoAsync(StudyBibleRoutes.SettingsPath); }),
                },
            },
        },
    };

    private static Node ToolTile(string label, string hint, System.Action<PointerEvent> onClick) => new Div
    {
        Class = "sb-tool",
        Children =
        {
            new Text(label) { Class = "sb-tool-title" },
            new Text(hint) { Class = "sb-muted" },
        },
        OnClick = onClick,
    };
}
