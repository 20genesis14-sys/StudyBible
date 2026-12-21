using System;
using System.Linq;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Short book name of the plan and history rows (oracle: apps/studybible-flutter/lib/data.dart
/// `bookShort`): the canonical abbreviation of the name profile — "Быт", "Пс", "Gen", "Ps" —
/// taken from the built-in catalog, never the translation's own full title. A code outside the
/// canon falls back to the module title, then to the code, as the oracle's `fallback` argument
/// does. `ReaderShell.BookAbbr` is the opposite order (module title first) and is what the book
/// tiles and the Home cards use, so the plan and the history keep this helper of their own.
/// </summary>
public static class BookShort
{
    /// <summary>Abbreviation of <paramref name="code"/> in <paramref name="profile"/>.</summary>
    public static string Of(CatalogModule? module, string code, NameProfile profile)
    {
        if (BookCode.TryCreate(code, out var parsed) && BookCatalog.Builtin.ByCode(parsed) is { } entry)
        {
            var abbr = entry.Abbr(profile);
            if (abbr.Length > 0)
            {
                return abbr;
            }
        }
        var title = module?.Books.FirstOrDefault(b => string.Equals(b.Code, code, StringComparison.Ordinal))?.Title;
        return string.IsNullOrEmpty(title) ? code : title;
    }
}
