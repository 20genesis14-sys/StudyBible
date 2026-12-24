using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AwAUI.Controls;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Chapters (Stage 3 M3): the chapter grid of the book in the {book} route parameter. The
// chapter count comes from the versification the module declares (catalog scan), and a tap
// opens the chapter — the reading position is stored before the reading screen appears.
internal sealed class ChaptersScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        string book = this.UseRouteParams().GetString("book", AppSettings.BookDefault) ?? AppSettings.BookDefault;
        string translation = AppSettings.Translation.Value;
        var page = new Div { Class = "sb-page" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.ChaptersName, book, translation,
                AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("Главы", "Chapters"), book));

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
        string moduleId = state.ModuleId;
        var module = state.ActiveModule;
        string bookName = ReaderShell.BookName(module, book, ReaderSession.Profile);
        int chapterCount = state.ChapterCount(book);
        page.Children.Add(new Text(bookName + " · "
            + ReaderShell.TranslationTitle(ReaderSession.Services.Catalog, moduleId) + " · "
            + (chapterCount > 0
                ? chapterCount.ToString(CultureInfo.InvariantCulture) + " " + Localization.Tr("глав", "chapters")
                : Localization.Tr("число глав неизвестно", "chapter count unknown")))
        { Class = "sb-muted" });

        if (chapterCount <= 0)
        {
            return page;
        }

        bool wide = AppSettings.IsWide;
        var chapters = Enumerable.Range(1, chapterCount).ToList();
        page.Children.Add(new ItemsRepeater
        {
            Class = "sb-chapter-grid",
            AriaLabel = Localization.Tr("Главы книги", "Book chapters"),
            Plain = true,
            ItemsSource = chapters,
            ItemTemplate = item => ChapterTile((int)item!, book, moduleId, router, translation),
            ItemKey = item => (int)item!,
            Lanes = wide ? 10 : 6,
            RowGap = 8,
            ColumnGap = 8,
            ItemHeight = 44,
        });
        return page;
    }

    private static Node ChapterTile(int chapter, string book, string moduleId, Router router, string translation) => new Div
    {
        Class = string.Equals(AppSettings.Book.Value, book, System.StringComparison.Ordinal)
                && AppSettings.Chapter.Value == chapter
            ? "sb-chapter active"
            : "sb-chapter",
        Children = new NodeList { new Text(chapter.ToString(CultureInfo.InvariantCulture)) { Class = "sb-chapter-text" } },
        OnClick = ev =>
        {
            ReaderSession.PreloadChapter(book, chapter);
            var opened = ReaderSession.OpenChapter(book, chapter);
            string activeModule = moduleId.Length > 0 ? moduleId : translation;
            _ = router.GoAsync(StudyBibleRoutes.Reading(activeModule, opened.Book, opened.Chapter));
        },
    };
}
