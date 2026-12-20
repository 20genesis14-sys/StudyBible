using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;
using Button = AwAUI.Controls.Button;

namespace StudyBible.AppHost;

// Stub screen of the reading flow: the chapter layout itself arrives in M4, so this screen
// only proves the navigation — it shows the three route parameters (translation, book,
// chapter), the stored reading position and moves between chapters through the router.
internal sealed class ReadingScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        RouteParams route = this.UseRouteParams();
        string translation = this.UseQueryParams().GetString(StudyBibleRoutes.TranslationQuery,
            AppSettings.TranslationDefault) ?? AppSettings.TranslationDefault;
        string book = route.GetString("book", AppSettings.BookDefault) ?? AppSettings.BookDefault;
        if (!int.TryParse(route.GetString("chapter", "1"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int chapter) || chapter < 1)
            chapter = 1;

        var page = new Div { Class = "sb-page" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.ReadingName, book, translation, chapter,
                Localization.Tr("Назад", "Back")),
            Localization.Tr("Чтение", "Reading"),
            translation + " · " + book + " " + chapter.ToString(CultureInfo.InvariantCulture)));

        var row = new Div { Class = "row" };
        if (chapter > 1)
            row.Children.Add(ChapterButton(router, translation, book, chapter - 1,
                Localization.Tr("Предыдущая", "Previous")));
        row.Children.Add(ChapterButton(router, translation, book, chapter + 1,
            Localization.Tr("Следующая", "Next")));

        var card = new Div
        {
            Class = "sb-card",
            Children =
            {
                new Text(Localization.Tr("Параметры маршрута", "Route parameters")) { Class = "sb-card-label" },
                new Text("translation=" + translation) { Class = "sb-muted" },
                new Text("book=" + book) { Class = "sb-muted" },
                new Text("chapter=" + chapter.ToString(CultureInfo.InvariantCulture)) { Class = "sb-muted" },
                new Text(Localization.Tr(
                    "Заглушка: постраничная вёрстка главы появится в M4.",
                    "Stub: the chapter layout arrives in M4."))
                { Class = "sb-muted" },
                row,
            },
        };
        if (ReaderSession.Failure is null)
        {
            card.Children.Add(new Text(Localization.Tr("Сохранённая позиция", "Stored position") + ": "
                + ReaderSession.State.Position) { Class = "sb-muted" });
        }
        page.Children.Add(card);
        return page;
    }

    private static Node ChapterButton(Router router, string translation, string book, int chapter, string label) =>
        new Button
        {
            Children = new NodeList { new Text(label) },
            OnClick = ev =>
            {
                if (ReaderSession.Failure is null)
                {
                    var opened = ReaderSession.OpenChapter(book, chapter);
                    _ = router.GoAsync(StudyBibleRoutes.Reading(translation, opened.Book, opened.Chapter));
                    return;
                }
                AppSettings.Book.Value = book;
                AppSettings.Chapter.Value = chapter;
                _ = router.GoAsync(StudyBibleRoutes.Reading(translation, book, chapter));
            },
        };
}
