using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Books (Stage 3 M3): the books of the active translation in two testament sections, each an
// ItemsRepeater (6 lanes on a wide window, 3 on a narrow one) driven by the module catalog.
// A tile opens the chapter grid of that book.
internal sealed class BooksScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        var page = new Div { Class = "sb-page" };
        string translation = AppSettings.Translation.Value;
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.BooksName, AppSettings.Book.Value, translation,
                AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("Книги", "Books"),
            Localization.Tr("Ветхий и Новый Завет", "Old and New Testament")));

        if (ReaderSession.Failure is { } failure)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children = { new Text(failure) { Class = "sb-muted" } },
            });
            return page;
        }

        var state = ReaderSession.State;
        var module = state.ActiveModule;
        var books = module is null
            ? new List<ShellBook>()
            : ReaderShell.BooksOf(module, ReaderSession.Profile).ToList();
        if (books.Count == 0)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children =
                {
                    new Text(Localization.Tr("В переводе нет книг.", "This translation carries no books."))
                    { Class = "sb-muted" },
                },
            });
            return page;
        }

        page.Children.Add(new Text(ReaderShell.TranslationTitle(ReaderSession.Services.Catalog, state.ModuleId)
            + " · " + books.Count.ToString(CultureInfo.InvariantCulture) + " "
            + Localization.Tr("книг", "books")) { Class = "sb-muted" });

        bool wide = AppSettings.IsWide;
        var oldTestament = books.Where(b => b.Testament == Testament.Old).ToList();
        var newTestament = books.Where(b => b.Testament == Testament.New).ToList();
        if (oldTestament.Count > 0)
        {
            page.Children.Add(Section(Localization.Tr("Ветхий Завет", "Old Testament"), oldTestament, wide, router, translation));
        }
        if (newTestament.Count > 0)
        {
            page.Children.Add(Section(Localization.Tr("Новый Завет", "New Testament"), newTestament, wide, router, translation));
        }
        return page;
    }

    private static Node Section(string title, List<ShellBook> books, bool wide, Router router, string translation) => new Div
    {
        Class = "sb-section",
        Children =
        {
            new Text(title) { Class = "sb-section-label" },
            new ItemsRepeater
            {
                Class = "sb-book-grid",
                Plain = true,
                AriaLabel = title,
                ItemsSource = books,
                ItemTemplate = item => BookTile((ShellBook)item!, wide, router, translation),
                ItemKey = item => ((ShellBook)item!).Code,
                Lanes = wide ? 6 : 3,
                RowGap = 8,
                ColumnGap = 8,
                EstimatedItemHeight = wide ? 64 : 104,
            },
        },
    };

    private static Node BookTile(ShellBook book, bool wide, Router router, string translation) => new Div
    {
        Class = book.Testament == Testament.Old ? "sb-book sb-book-old" : "sb-book sb-book-new",
        Children =
        {
            new Text(wide ? book.Name : book.Abbr) { Class = "sb-book-name" },
            new Text(book.ChapterCount > 0 ? book.ChapterCount.ToString(CultureInfo.InvariantCulture) : "-")
            { Class = "sb-book-chapters" },
        },
        OnClick = ev =>
        {
            ReaderSession.SelectBook(book.Code);
            _ = router.GoAsync(StudyBibleRoutes.Chapters(book.Code));
        },
    };
}
