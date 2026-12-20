using AwAUI.Router;
using AwAUI.UI;
using Button = AwAUI.Controls.Button;

namespace StudyBible.AppHost;

// Stub screen: the rail and the router are final, the reading layout is not.
internal sealed class HomeScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        string book = AppSettings.Book.Value;
        int chapter = AppSettings.Chapter.Value;
        string translation = AppSettings.Translation.Value;

        return new Div
        {
            Class = "page",
            Children =
            {
                new Text(Localization.Tr("Главная", "Home")) { Class = "page-title" },
                new Text(Localization.Tr(
                    "Оболочка читалки: разделы и маршруты работают, вёрстка экранов — следующие вехи.",
                    "Reader shell: sections and routes work; screen layout lands in the following milestones."))
                { Class = "page-subtitle" },
                new Div
                {
                    Class = "card",
                    Children =
                    {
                        new Text(Localization.Tr("Продолжить чтение", "Continue reading")) { Class = "card-title" },
                        new Text(translation + " · " + book + " " + chapter) { Class = "muted" },
                        new Div
                        {
                            Class = "row",
                            Children =
                            {
                                new Button
                                {
                                    IsAccent = true,
                                    Children = new NodeList { new Text(Localization.Tr("Открыть главу", "Open chapter")) },
                                    OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.Reading(translation, book, chapter)); },
                                },
                                new Button
                                {
                                    Children = new NodeList { new Text(Localization.Tr("Книги", "Books")) },
                                    OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.BooksPath); },
                                },
                            },
                        },
                    },
                },
            },
        };
    }
}
