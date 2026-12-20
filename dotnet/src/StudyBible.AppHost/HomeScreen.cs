using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Home (Stage 3 M3): real reading position and the installed translations. The Continue card
// resumes the last chapter stored in the settings, the translations block switches the active
// translation, and the tool tiles lead to Modules and Settings. The search row is a stub —
// AwAUI 0.2.26 has no SearchBox and the search screen is a later milestone.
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
                new Div
                {
                    Class = "sb-search",
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Поиск по Библии", "Search the Bible")) { Class = "sb-search-text" },
                    },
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
