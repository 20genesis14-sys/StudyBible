using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Short book name of the plan and history rows (oracle: apps/studybible-flutter/lib/data.dart
/// `bookShort`): the 66 canon codes of the built-in catalog, with the oracle's own English table
/// (kShortNameEn — "Ge", "Ex", "Mt", "Jn", "1Jn") and the canon abbreviations of the name profile
/// for Russian (kCatalog short names — "Быт", "Исх", "Мф", "Ин"). A code outside the canon, or a
/// code the catalog does not know, comes back as the code itself: the oracle's plan and history
/// screens call `bookShort(code)` with no fallback argument
/// (plan_screen.dart `_readingTitle`, history_screen.dart), so the translation's title never
/// enters these rows. `ReaderShell.BookAbbr` keeps the module title for the book tiles and the
/// Home cards.
/// </summary>
public static class BookShort
{
    /// <summary>English short names, one for one with the oracle's kShortNameEn.</summary>
    private static readonly Dictionary<string, string> EnglishShortNames = new(StringComparer.Ordinal)
    {
        ["GEN"] = "Ge",
        ["EXO"] = "Ex",
        ["LEV"] = "Lev",
        ["NUM"] = "Num",
        ["DEU"] = "Deut",
        ["JOS"] = "Josh",
        ["JDG"] = "Judg",
        ["RUT"] = "Ruth",
        ["1SA"] = "1Sam",
        ["2SA"] = "2Sam",
        ["1KI"] = "1Ki",
        ["2KI"] = "2Ki",
        ["1CH"] = "1Chr",
        ["2CH"] = "2Chr",
        ["EZR"] = "Ezra",
        ["NEH"] = "Neh",
        ["EST"] = "Esth",
        ["JOB"] = "Job",
        ["PSA"] = "Ps",
        ["PRO"] = "Prov",
        ["ECC"] = "Eccl",
        ["SNG"] = "Song",
        ["ISA"] = "Isa",
        ["JER"] = "Jer",
        ["LAM"] = "Lam",
        ["EZK"] = "Ezek",
        ["DAN"] = "Dan",
        ["HOS"] = "Hos",
        ["JOL"] = "Joel",
        ["AMO"] = "Amos",
        ["OBA"] = "Obad",
        ["JON"] = "Jonah",
        ["MIC"] = "Mic",
        ["NAM"] = "Nah",
        ["HAB"] = "Hab",
        ["ZEP"] = "Zeph",
        ["HAG"] = "Hag",
        ["ZEC"] = "Zech",
        ["MAL"] = "Mal",
        ["MAT"] = "Mt",
        ["MRK"] = "Mk",
        ["LUK"] = "Lk",
        ["JHN"] = "Jn",
        ["ACT"] = "Acts",
        ["ROM"] = "Rom",
        ["1CO"] = "1Cor",
        ["2CO"] = "2Cor",
        ["GAL"] = "Gal",
        ["EPH"] = "Eph",
        ["PHP"] = "Phil",
        ["COL"] = "Col",
        ["1TH"] = "1Thess",
        ["2TH"] = "2Thess",
        ["1TI"] = "1Tim",
        ["2TI"] = "2Tim",
        ["TIT"] = "Titus",
        ["PHM"] = "Phlm",
        ["HEB"] = "Heb",
        ["JAS"] = "Jas",
        ["1PE"] = "1Pet",
        ["2PE"] = "2Pet",
        ["1JN"] = "1Jn",
        ["2JN"] = "2Jn",
        ["3JN"] = "3Jn",
        ["JUD"] = "Jude",
        ["REV"] = "Rev",
    };

    /// <summary>Short name of <paramref name="code"/> as the plan and history rows show it.</summary>
    public static string Of(string? code, NameProfile profile)
    {
        string text = code ?? string.Empty;
        if (!BookCode.TryCreate(text, out var parsed)
            || BookCatalog.Builtin.ByCode(parsed) is not { Canonical: true } entry)
        {
            return text;
        }
        if (profile == NameProfile.English && EnglishShortNames.TryGetValue(entry.Code.AsString(), out string? name))
        {
            return name;
        }
        string abbr = entry.Abbr(profile);
        return abbr.Length > 0 ? abbr : text;
    }
}
