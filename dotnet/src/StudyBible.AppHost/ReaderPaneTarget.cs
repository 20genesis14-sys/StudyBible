using System;
using System.Linq;
using StudyBible.Core;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

/// <summary>
/// Position the second reader pane resolves to: module, book, chapter and verse. Kept free of
/// the shell so the tests drive the same decision.
/// </summary>
internal readonly record struct PaneTarget(string Module, string Book, int Chapter, int Verse);

/// <summary>
/// Position resolution and absent-state wording of the second reader pane, mirroring the
/// Flutter oracle (<c>reader_pane.dart</c> <c>_readingBody</c>): a book the module lacks keeps
/// its identity and shows an honest absent state instead of another book's text.
/// </summary>
internal static class ReaderPaneTarget
{
    /// <summary>
    /// Resolve a requested pane position against the installed module. An empty book falls back
    /// to the module's first book; a book the module lacks is kept as requested and the chapter
    /// is clamped only against the chapter count of a book the module actually carries.
    /// Returns null when neither the request nor the module names a book.
    /// </summary>
    public static PaneTarget? Resolve(string module, string book, int chapter, int verse, CatalogModule? info)
    {
        if (book.Length == 0 && info is not null && info.Books.Count > 0)
        {
            book = info.Books[0].Code;
        }
        if (book.Length == 0)
        {
            return null;
        }
        int chapters = 0;
        if (info is not null)
        {
            foreach (var entry in info.Books)
            {
                if (string.Equals(entry.Code, book, StringComparison.Ordinal))
                {
                    chapters = entry.ChapterCount;
                    break;
                }
            }
        }
        if (chapter < 1)
        {
            chapter = 1;
        }
        if (chapters > 0 && chapter > chapters)
        {
            chapter = chapters;
        }
        return new PaneTarget(module, book, chapter, Math.Max(0, verse));
    }

    /// <summary>
    /// The absent state shown in place of a chapter: a book the module lacks is named with the
    /// module, a missing chapter of a present book keeps the generic message.
    /// </summary>
    public static string UnavailableMessage(string module, string book, CatalogModule? info, NameProfile profile)
    {
        if (info is not null && !info.Books.Any(b => string.Equals(b.Code, book, StringComparison.Ordinal)))
        {
            string moduleTitle = info.Title.Length > 0 ? info.Title : info.Id;
            string bookName = ReaderShell.BookName(info, book, profile);
            return Localization.Tr(
                "Книга «" + bookName + "» отсутствует в переводе «" + moduleTitle + "»",
                "Book \"" + bookName + "\" is not in \"" + moduleTitle + "\"");
        }
        return Localization.Tr("Глава недоступна в этом переводе", "Chapter unavailable in this translation");
    }
}
