using AwAUI.Router;
using AwAUI.UI;
using Button = AwAUI.Controls.Button;

namespace StudyBible.AppHost;

// Stub screen: the book list comes from the module catalogue in a later milestone.
internal sealed class BooksScreen : Component
{
    // USFM/Paratext codes, the same ids the modules and versifications use.
    private static readonly string[] StubBooks = ["GEN", "EXO", "PSA", "JHN"];

    protected override Node Build()
    {
        Router router = this.UseRouter();
        var row = new Div { Class = "row" };
        foreach (string book in StubBooks)
        {
            row.Children.Add(new Button
            {
                Children = new NodeList { new Text(book) },
                OnClick = ev =>
                {
                    AppSettings.Book.Value = book;
                    _ = router.GoAsync(StudyBibleRoutes.Chapters(book));
                },
            });
        }

        return new Div
        {
            Class = "page",
            Children =
            {
                new Text(Localization.Tr("Книги", "Books")) { Class = "page-title" },
                new Text(Localization.Tr(
                    "Заглушка: список книг появится вместе со слоем данных.",
                    "Stub: the real book list arrives with the data layer wiring."))
                { Class = "page-subtitle" },
                new Div
                {
                    Class = "card",
                    Children =
                    {
                        new Text(Localization.Tr("Канон", "Canon")) { Class = "card-title" },
                        row,
                    },
                },
            },
        };
    }
}
