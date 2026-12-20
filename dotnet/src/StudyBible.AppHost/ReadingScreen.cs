using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;
using Button = AwAUI.Controls.Button;

namespace StudyBible.AppHost;

// Stub screen: shows the three route parameters (translation, book, chapter) the
// reading flow will consume, and moves between chapters through the router.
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

        var row = new Div { Class = "row" };
        if (chapter > 1)
            row.Children.Add(ChapterButton(router, translation, book, chapter - 1,
                Localization.Tr("Предыдущая", "Previous")));
        row.Children.Add(ChapterButton(router, translation, book, chapter + 1,
            Localization.Tr("Следующая", "Next")));

        return new Div
        {
            Class = "page",
            Children =
            {
                new Text(Localization.Tr("Чтение", "Reading")) { Class = "page-title" },
                new Text(translation + " · " + book + " " + chapter.ToString(CultureInfo.InvariantCulture))
                { Class = "page-subtitle" },
                new Div
                {
                    Class = "card",
                    Children =
                    {
                        new Text(Localization.Tr("Параметры маршрута", "Route parameters")) { Class = "card-title" },
                        new Text("translation=" + translation) { Class = "muted" },
                        new Text("book=" + book) { Class = "muted" },
                        new Text("chapter=" + chapter.ToString(CultureInfo.InvariantCulture)) { Class = "muted" },
                        new Text(Localization.Tr(
                            "Заглушка: постраничная вёрстка главы появится в следующей вехе.",
                            "Stub: the chapter layout arrives in the next milestone."))
                        { Class = "muted" },
                        row,
                    },
                },
            },
        };
    }

    private static Node ChapterButton(Router router, string translation, string book, int chapter, string label) =>
        new Button
        {
            Children = new NodeList { new Text(label) },
            OnClick = ev =>
            {
                AppSettings.Book.Value = book;
                AppSettings.Chapter.Value = chapter;
                _ = router.GoAsync(StudyBibleRoutes.Reading(translation, book, chapter));
            },
        };
}
