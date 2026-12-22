using System;
using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;

namespace StudyBible.AppHost;

// Route table of the reader shell (AwAUI.Router, config mode: no .awaui markup, no
// source generator). Shapes follow the design-line navigation contract:
//   /home, /books, /books/{book}, /read/{book}/{chapter}, /settings, /modules
// with the translation carried in the `translation` query parameter, so a deep link
// and a history entry fully describe a screen.
internal static class StudyBibleRoutes
{
    public const string HomeName = "home";
    public const string BooksName = "books";
    public const string ChaptersName = "chapters";
    public const string ReadingName = "reading";
    public const string SettingsName = "settings";
    public const string ModulesName = "modules";
    public const string PlanName = "plan";
    public const string HistoryName = "history";
    public const string SearchName = "search";
    public const string EntriesName = "entries";

    public const string HomePath = "/home";
    public const string BooksPath = "/books";
    public const string SettingsPath = "/settings";
    public const string ModulesPath = "/modules";
    public const string PlanPath = "/plan";
    public const string HistoryPath = "/history";
    public const string SearchPath = "/search";
    public const string EntriesPath = "/entries";
    public const string ChaptersTemplate = "/books/{book}";
    public const string ReadingTemplate = "/read/{book}/{chapter}";

    public const string TranslationQuery = "translation";

    public static string Chapters(string book) =>
        "/books/" + Uri.EscapeDataString(book);

    public static string Reading(string translation, string book, int chapter) =>
        "/read/" + Uri.EscapeDataString(book) + "/" + chapter.ToString(CultureInfo.InvariantCulture)
        + "?" + TranslationQuery + "=" + Uri.EscapeDataString(translation);

    // Up-table of the hierarchical navigation, one place for every screen header:
    // chapter -> book -> books -> home, settings/library -> back to reading. This
    // milestone ships the table only; the header arrow that calls it arrives with
    // the real screens (M3/M4), while history back (Alt+Left) is live in AppShell.
    public static string UpLocation(string routeName, string book, string translation, int chapter) => routeName switch
    {
        ReadingName => Chapters(book),
        ChaptersName => BooksPath,
        BooksName => HomePath,
        PlanName or HistoryName or EntriesName => HomePath,
        SettingsName or ModulesName or SearchName => Reading(translation, book, chapter),
        _ => HomePath,
    };

    // Debug-only evidence hook: STUDYBIBLE_START_ROUTE=/search dotnet run … opens the shell on
    // that page. Release builds ignore the variable so a stray environment cannot reroute the app.
    public static Router Create()
    {
        string start = HomePath;
#if DEBUG
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_START_ROUTE") is { Length: > 0 } route)
        {
            start = route;
        }
#endif
        return Router.Create(Configure, new MemoryRouterHistory(start));
    }

    private static void Configure(RouterBuilder routes)
    {
        routes.InitialLocation = HomePath;
        routes.Shell(
            static _ => new AppShell(),
            shell =>
            {
                shell.Page(HomePath, static _ => new HomeScreen(), name: HomeName, meta: Title("Home"));
                shell.Page(BooksPath, static _ => new BooksScreen(), name: BooksName, meta: Title("Books"));
                shell.Page(ChaptersTemplate, static _ => new ChaptersScreen(), name: ChaptersName, meta: Title("Chapters"));
                shell.Page(ReadingTemplate, static _ => new ReadingScreen(), name: ReadingName, meta: Title("Reading"));
                shell.Page(SettingsPath, static _ => new SettingsScreen(), name: SettingsName, meta: Title("Settings"));
                shell.Page(ModulesPath, static _ => new ModulesScreen(), name: ModulesName, meta: Title("Modules"));
                shell.Page(PlanPath, static _ => new ReadingPlanScreen(), name: PlanName, meta: Title("Plan"));
                shell.Page(HistoryPath, static _ => new ReadingHistoryScreen(), name: HistoryName, meta: Title("History"));
                shell.Page(SearchPath, static _ => new SearchScreen(), name: SearchName, meta: Title("Search"));
                shell.Page(EntriesPath, static _ => new EntriesScreen(), name: EntriesName, meta: Title("Entries"));
                shell.NotFound(static _ => new NotFoundScreen(), Title("Not found"));
            },
            pathPrefix: null,
            name: "shell",
            meta: new RouteMeta());
    }

    private static RouteMeta Title(string title) => new() { Title = title };
}
