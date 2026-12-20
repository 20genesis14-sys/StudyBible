using AwAUI.Router;
using AwAUI.UI;
using Button = AwAUI.Controls.Button;

namespace StudyBible.AppHost;

// Stub screen: the chapter grid reads the {book} route parameter.
internal sealed class ChaptersScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        string book = this.UseRouteParams().GetString("book", AppSettings.BookDefault) ?? AppSettings.BookDefault;
        string translation = AppSettings.Translation.Value;

        var row = new Div { Class = "row" };
        for (int chapter = 1; chapter <= 5; chapter++)
        {
            int target = chapter;
            row.Children.Add(new Button
            {
                Children = new NodeList { new Text(target.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                OnClick = ev =>
                {
                    AppSettings.Book.Value = book;
                    AppSettings.Chapter.Value = target;
                    _ = router.GoAsync(StudyBibleRoutes.Reading(translation, book, target));
                },
            });
        }

        return new Div
        {
            Class = "page",
            Children =
            {
                new Text(Localization.Tr("Главы", "Chapters")) { Class = "page-title" },
                new Text(Localization.Tr("Книга маршрута", "Route book") + ": " + book) { Class = "page-subtitle" },
                new Div
                {
                    Class = "card",
                    Children =
                    {
                        new Text(Localization.Tr("Главы 1–5", "Chapters 1–5")) { Class = "card-title" },
                        row,
                    },
                },
            },
        };
    }
}
