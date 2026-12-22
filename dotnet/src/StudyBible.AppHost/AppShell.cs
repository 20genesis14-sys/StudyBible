using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI;
using AwAUI.Router;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Reader shell: the navigation rail on a wide window, a bottom navigation bar under 600 CSS px,
// and the outlet that renders the routed screen. The shell fills the window itself and honours
// the platform safe area, so the rail and the bar never sit under a status bar or a home
// indicator.
internal sealed class AppShell : Component
{
    // Alt+Left walks the router history back from anywhere in the shell.
    private static readonly KeyGesture HistoryBackGesture = KeyGesture.Parse("Alt+Left");

    private FluentThemeVariant? _appliedTheme;
    private Router? _router;
    private InputManager? _input;
    private UIRoot? _root;

    protected override void OnMount()
    {
        ApplyTheme();
        HookHistoryKeys();
        HookViewportWidth();
    }

    protected override void OnUnmount()
    {
        if (_input is not null) _input.PreviewKeyDown -= OnPreviewKeyDown;
        _input = null;
        if (_root is not null) _root.LayoutCompleted -= OnLayoutCompleted;
        _root = null;
    }

    protected override Node Build()
    {
        Router router = this.UseRouter();
        _router = router;
        ApplyTheme();
        HookHistoryKeys();
        HookViewportWidth();

        string book = AppSettings.Book.Value;
        int chapter = AppSettings.Chapter.Value;
        string translation = AppSettings.Translation.Value;
        string currentPath = router.FullPath;

        // Rail composition pinned by the rail test over ReaderShell.RailSections: one item per
        // destination, in order, no duplicates.
        var navigation = new List<Node>(ReaderShell.RailSections.Count);
        foreach (var section in ReaderShell.RailSections)
        {
            navigation.Add(NavItem(router, RailLabel(section), RailPath(section, translation, book, chapter), currentPath));
        }

        double height = AppSettings.WindowHeight.Value;
        var shell = new Div
        {
            Class = (AppSettings.IsNarrow ? "app-shell narrow " : "app-shell wide ")
                + (AppSettings.IsDark.Value ? "sb-dark" : "sb-light"),
            // The shell fills the window explicitly: a percentage height chain does not reach
            // the shell through the router view, which leaves the pages short of the bottom edge.
            // --sb-vh hands the same height to the scroll pages.
            Style = height > 0
                ? string.Create(CultureInfo.InvariantCulture, $"height:{height:0}px;--sb-vh:{height:0}px")
                : string.Empty,
        };

        // The tree keeps the same shape in both layouts — rail, outlet, bottom bar — and only
        // the stylesheet hides one of them: moving the outlet between layouts would remount the
        // page component AwAUI holds for the current route.
        var rail = new Div { Class = "nav-rail" };
        rail.Children.Add(new Text("StudyBible") { Class = "brand" });
        foreach (Node item in navigation)
        {
            rail.Children.Add(item);
        }
        rail.Children.Add(new Div
        {
            Class = "nav-footer",
            Children =
            {
                new Div
                {
                    Class = "chip",
                    Children = new NodeList { new Text(ThemeLabel()) },
                    OnClick = _ => ReaderSession.ToggleTheme(),
                },
                new Div
                {
                    Class = "chip",
                    Children = new NodeList { new Text(LanguageLabel()) },
                    OnClick = _ => ReaderSession.ToggleLanguage(),
                },
            },
        });
        shell.Children.Add(rail);
        shell.Children.Add(Content());
        shell.Children.Add(BottomBar(router, currentPath, translation, book, chapter));
        return shell;
    }

    private static string RailLabel(string section) => section switch
    {
        "home" => Localization.Tr("Главная", "Home"),
        "books" => Localization.Tr("Книги", "Books"),
        "chapters" => Localization.Tr("Главы", "Chapters"),
        "reading" => Localization.Tr("Чтение", "Reading"),
        "search" => Localization.Tr("Поиск", "Search"),
        "entries" => Localization.Tr("Записи", "Entries"),
        "library" => Localization.Tr("Библиотека", "Library"),
        "settings" => Localization.Tr("Настройки", "Settings"),
        _ => section,
    };

    private static string RailPath(string section, string translation, string book, int chapter) => section switch
    {
        "home" => StudyBibleRoutes.HomePath,
        "books" => StudyBibleRoutes.BooksPath,
        "chapters" => StudyBibleRoutes.Chapters(book),
        "reading" => StudyBibleRoutes.Reading(translation, book, chapter),
        "search" => StudyBibleRoutes.SearchPath,
        "entries" => StudyBibleRoutes.EntriesPath,
        "library" => StudyBibleRoutes.ModulesPath,
        "settings" => StudyBibleRoutes.SettingsPath,
        _ => StudyBibleRoutes.HomePath,
    };

    private static Node BottomBar(Router router, string currentPath, string translation, string book, int chapter) =>
        new Div
        {
            Class = "nav-bar",
            Children =
            {
                NavItem(router, Localization.Tr("Главная", "Home"), StudyBibleRoutes.HomePath, currentPath),
                NavItem(router, Localization.Tr("Книги", "Books"), StudyBibleRoutes.BooksPath, currentPath),
                NavItem(router, Localization.Tr("Главы", "Chapters"), StudyBibleRoutes.Chapters(book), currentPath),
                NavItem(router, Localization.Tr("Чтение", "Reading"),
                    StudyBibleRoutes.Reading(translation, book, chapter), currentPath),
                NavItem(router, Localization.Tr("Библиотека", "Library"), StudyBibleRoutes.ModulesPath, currentPath),
                NavItem(router, Localization.Tr("Настройки", "Settings"), StudyBibleRoutes.SettingsPath, currentPath),
            },
        };

    private static Node Content() => new Div
    {
        Class = "nav-content",
        Children = new NodeList { new RouterOutlet { Class = "outlet" } },
    };

    private static string ThemeLabel() => Localization.Tr("Тема", "Theme") + ": "
        + (AppSettings.IsDark.Value ? Localization.Tr("тёмная", "dark") : Localization.Tr("светлая", "light"));

    private static string LanguageLabel() => Localization.Tr("Язык", "Language") + ": "
        + (AppSettings.Language.Value == "ru" ? "RU" : "EN");

    // SetVariant walks theme resources, so it runs when the variant actually changes.
    private void ApplyTheme()
    {
        if (Root is not { } root) return;
        FluentThemeVariant variant = AppSettings.IsDark.Value ? FluentThemeVariant.Dark : FluentThemeVariant.Light;
        if (_appliedTheme == variant) return;
        _appliedTheme = variant;
        FluentTheme.SetVariant(root, variant);
    }

    // Root-level key capture on the window's InputManager, so the shortcut works
    // wherever focus sits. Router 0.2.26 exposes no forward-navigation API
    // (RouterHistory.CanForward is not reachable through Router), so only back is
    // wired; the check stays false until the shell is inside a router context.
    private void HookHistoryKeys()
    {
        if (_input is not null || Root is not { } root) return;
        _input = root.Input;
        _input.PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnPreviewKeyDown(KeyEvent e)
    {
        if (e.IsRepeat || _router is null) return;
        if (!e.Matches(HistoryBackGesture) || !_router.CanGoBack) return;
        e.PreventDefault();
        _ = _router.GoBackAsync();
    }

    // The layout follows the window size and the grids take their lane count from it, so the
    // shell publishes every completed layout into AppSettings cells the screens read.
    private void HookViewportWidth()
    {
        if (_root is not null || Root is not { } root) return;
        _root = root;
        _root.LayoutCompleted += OnLayoutCompleted;
        PublishViewport(root.ViewportSize);
    }

    private void OnLayoutCompleted(UIRoot root) => PublishViewport(root.ViewportSize);

    private static void PublishViewport(Size size)
    {
        if (size.Width > 0 && Math.Abs(size.Width - AppSettings.WindowWidth.Value) > 0.5)
        {
            AppSettings.WindowWidth.Value = size.Width;
        }
        if (size.Height > 0 && Math.Abs(size.Height - AppSettings.WindowHeight.Value) > 0.5)
        {
            AppSettings.WindowHeight.Value = size.Height;
        }
    }

    private static Node NavItem(Router router, string label, string path, string currentPath) => new Div
    {
        Class = IsActive(currentPath, path) ? "nav-item active" : "nav-item",
        Children = new NodeList { new Text(label) },
        OnClick = ev => { _ = router.GoAsync(path); },
    };

    // Exact location match of the path with the query dropped: /books is not active on
    // /books/GEN (that is Chapters), and Chapters does not light up on /read/...
    private static bool IsActive(string currentPath, string targetPath) =>
        string.Equals(PathOnly(currentPath), PathOnly(targetPath), StringComparison.Ordinal);

    private static string PathOnly(string path)
    {
        int query = path.IndexOf('?', StringComparison.Ordinal);
        return query < 0 ? path : path.Substring(0, query);
    }
}
