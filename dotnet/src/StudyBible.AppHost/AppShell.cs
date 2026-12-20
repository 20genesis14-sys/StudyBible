using System;
using AwAUI.Router;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace StudyBible.AppHost;

// Reader shell: a fixed navigation rail plus the outlet that renders the routed screen.
// The rail is final; the screens behind the outlet are stubs in this milestone.
internal sealed class AppShell : Component
{
    private FluentThemeVariant? _appliedTheme;

    protected override void OnMount() => ApplyTheme();

    protected override Node Build()
    {
        Router router = this.UseRouter();
        ApplyTheme();

        string book = AppSettings.Book.Value;
        int chapter = AppSettings.Chapter.Value;
        string translation = AppSettings.Translation.Value;

        return new Div
        {
            Class = "app-shell",
            Children =
            {
                new Div
                {
                    Class = "nav-rail",
                    Children =
                    {
                        new Text("StudyBible") { Class = "brand" },
                        NavItem(router, Localization.Tr("Главная", "Home"), StudyBibleRoutes.HomePath),
                        NavItem(router, Localization.Tr("Книги", "Books"), StudyBibleRoutes.BooksPath),
                        NavItem(router, Localization.Tr("Главы", "Chapters"), StudyBibleRoutes.Chapters(book)),
                        NavItem(router, Localization.Tr("Чтение", "Reading"),
                            StudyBibleRoutes.Reading(translation, book, chapter)),
                        NavItem(router, Localization.Tr("Библиотека", "Library"), StudyBibleRoutes.ModulesPath),
                        NavItem(router, Localization.Tr("Настройки", "Settings"), StudyBibleRoutes.SettingsPath),
                        new Div
                        {
                            Class = "nav-footer",
                            Children =
                            {
                                new Div
                                {
                                    Class = "chip",
                                    Children = new NodeList { new Text(ThemeLabel()) },
                                    OnClick = _ => AppSettings.IsDark.Value = !AppSettings.IsDark.Value,
                                },
                                new Div
                                {
                                    Class = "chip",
                                    Children = new NodeList { new Text(LanguageLabel()) },
                                    OnClick = _ => ToggleLanguage(),
                                },
                            },
                        },
                    },
                },
                new Div
                {
                    Class = "nav-content",
                    Children = new NodeList { new RouterOutlet() },
                },
            },
        };
    }

    private static string ThemeLabel() => Localization.Tr("Тема", "Theme") + ": "
        + (AppSettings.IsDark.Value ? Localization.Tr("тёмная", "dark") : Localization.Tr("светлая", "light"));

    private static string LanguageLabel() => Localization.Tr("Язык", "Language") + ": "
        + (AppSettings.Language.Value == "ru" ? "RU" : "EN");

    private static void ToggleLanguage() =>
        AppSettings.Language.Value = AppSettings.Language.Value == "ru" ? "en" : "ru";

    // SetVariant walks theme resources, so it runs when the variant actually changes.
    private void ApplyTheme()
    {
        if (Root is not { } root) return;
        FluentThemeVariant variant = AppSettings.IsDark.Value ? FluentThemeVariant.Dark : FluentThemeVariant.Light;
        if (_appliedTheme == variant) return;
        _appliedTheme = variant;
        FluentTheme.SetVariant(root, variant);
    }

    private static Node NavItem(Router router, string label, string path) => new Div
    {
        Class = router.IsActive(path, false) ? "nav-item active" : "nav-item",
        Children = new NodeList { new Text(label) },
        OnClick = ev => { _ = router.GoAsync(path); },
    };
}
