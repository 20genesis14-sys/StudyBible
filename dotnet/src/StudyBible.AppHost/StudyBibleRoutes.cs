using System;
using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;

namespace StudyBible.AppHost;

// Route table of the reader shell (AwAUI.Router, config mode: no .awaui markup, no
// source generator). Every route carries its parameters in the path so a deep link
// and a history entry fully describe the screen: book, chapter and translation.
internal static class StudyBibleRoutes
{
    public const string HomeName = "home";
    public const string BooksName = "books";
    public const string ChaptersName = "chapters";
    public const string ReadingName = "reading";
    public const string SettingsName = "settings";
    public const string ModulesName = "modules";

    public const string HomePath = "/home";
    public const string BooksPath = "/books";
    public const string SettingsPath = "/settings";
    public const string ModulesPath = "/modules";
    public const string ChaptersTemplate = "/books/{book}/chapters";
    public const string ReadingTemplate = "/reading/{translation}/{book}/{chapter}";

    public static string Chapters(string book) =>
        "/books/" + Uri.EscapeDataString(book) + "/chapters";

    public static string Reading(string translation, string book, int chapter) =>
        "/reading/" + Uri.EscapeDataString(translation) + "/" + Uri.EscapeDataString(book) + "/"
        + chapter.ToString(CultureInfo.InvariantCulture);

    public static Router Create() => Router.Create(Configure, new MemoryRouterHistory(HomePath));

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
                shell.NotFound(static _ => new NotFoundScreen(), Title("Not found"));
            },
            pathPrefix: null,
            name: "shell",
            meta: new RouteMeta());
    }

    private static RouteMeta Title(string title) => new() { Title = title };
}
