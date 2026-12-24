using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace StudyBible.Core;

/// <summary>Verse reference parsed from an omnibox query: catalog book code, chapter, start verse.</summary>
public readonly record struct QueryRef(string Book, int Chapter, int Verse, int VerseEnd)
{
    public override string ToString() => Book + " " + Chapter.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ":" + Verse.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Omnibox reference parsing (Stage 4 M2): port of apps/studybible-flutter/lib/refs.dart
/// parseQueryRef — the whole query is one reference «Book Ch[:V[-V]]» («Ин 3:16», «ин 3 16»,
/// «Быт 1» → verse 1, «John 3:16»). Book names resolve through the Russian, English and OSIS
/// abbreviation tables of the oracle, then — a deliberate extension beyond the oracle, whose
/// _bookOf consults only those tables (refs.dart:476-480) — through the canonical catalog
/// codes themselves («JHN 3:16»), so a pasted catalog reference still resolves.
/// </summary>
public static class QueryRefParser
{
    private static readonly Regex Pattern = new(
        @"^\s*((?:[1-4]\s*)?[A-Za-zА-Яа-яЁё\.]+(?:\s+[A-Za-zА-Яа-яЁё\.]+){0,2})\s+(\d{1,3})(?:\s*[:：,\.\s]\s*(\d{1,3}[a-e]?)(?:\s*[-–—]\s*(\d{1,3}[a-e]?))?)?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Parse the whole query as one reference; null when it is a search query instead.</summary>
    public static QueryRef? Parse(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }
        var m = Pattern.Match(query);
        if (m.Success)
        {
            var book = BookOf(m.Groups[1].Value);
            if (book is not null && int.TryParse(m.Groups[2].Value, out var ch) && ch > 0)
            {
                var vs = 1;
                if (m.Groups[3].Success)
                {
                    if (!int.TryParse(TrimPartLetter(m.Groups[3].Value), out vs))
                    {
                        vs = 0;
                    }
                }
                var ve = vs;
                if (m.Groups[4].Success && int.TryParse(TrimPartLetter(m.Groups[4].Value), out var end))
                {
                    ve = end;
                }
                if (vs > 0)
                {
                    return new QueryRef(book, ch, vs, ve);
                }
            }
        }
        return null;
    }

    private static string TrimPartLetter(string raw) =>
        raw.Length > 0 && raw[raw.Length - 1] is >= 'a' and <= 'e' ? raw.Substring(0, raw.Length - 1) : raw;

    /// <summary>Book name of any supported language/table → catalog code; null when unknown.</summary>
    public static string? BookOf(string raw)
    {
        var s = raw.Trim().ToLowerInvariant();
        if (s.EndsWith('.'))
        {
            s = s.Substring(0, s.Length - 1);
        }
        s = Regex.Replace(s, @"\s+", " ");
        if (RuBooks.TryGetValue(s, out var code) || EnBooks.TryGetValue(s, out code) || OsisBooks.TryGetValue(s, out code))
        {
            return code;
        }
        // Canonical catalog codes themselves («JHN», «1CO»): a deliberate .NET-only extension —
        // the oracle's _bookOf consults ONLY the abbreviation tables (refs.dart:476-480), so
        // «JHN 3:16» is a plain text query there but resolves as a reference here (DECISIONS,
        // M2 recorded deviations). The builtin catalog decides what a code is.
        var upper = s.ToUpperInvariant();
        if (BookCode.TryCreate(upper, out var bc) && BookCatalog.Builtin.ByCode(bc) is not null)
        {
            return upper;
        }
        return null;
    }

    // Russian abbreviations — port of refs.dart _ruBooks.
    private static readonly Dictionary<string, string> RuBooks = new(StringComparer.Ordinal)
    {
        ["быт"] = "GEN", ["бытие"] = "GEN", ["исх"] = "EXO", ["исход"] = "EXO",
        ["лев"] = "LEV", ["левит"] = "LEV", ["чис"] = "NUM", ["числ"] = "NUM", ["числа"] = "NUM",
        ["втор"] = "DEU", ["нав"] = "JOS", ["ис нав"] = "JOS", ["и нав"] = "JOS", ["иисуса навина"] = "JOS",
        ["суд"] = "JDG", ["судей"] = "JDG", ["руф"] = "RUT", ["руфь"] = "RUT",
        ["1 цар"] = "1SA", ["1цар"] = "1SA", ["1 сам"] = "1SA", ["2 цар"] = "2SA", ["2цар"] = "2SA", ["2 сам"] = "2SA",
        ["3 цар"] = "1KI", ["3цар"] = "1KI", ["3царств"] = "1KI", ["4 цар"] = "2KI", ["4цар"] = "2KI", ["4царств"] = "2KI",
        ["1 пар"] = "1CH", ["1пар"] = "1CH", ["1 хрон"] = "1CH", ["1 лет"] = "1CH", ["1лет"] = "1CH", ["1 летопись"] = "1CH",
        ["2 пар"] = "2CH", ["2пар"] = "2CH", ["2 хрон"] = "2CH", ["2 лет"] = "2CH", ["2лет"] = "2CH", ["2 летопись"] = "2CH",
        ["езд"] = "EZR", ["ездра"] = "EZR", ["ездры"] = "EZR", ["неем"] = "NEH", ["неемия"] = "NEH",
        ["эсф"] = "EST", ["эсфирь"] = "EST", ["иов"] = "JOB",
        ["пс"] = "PSA", ["псал"] = "PSA", ["псалом"] = "PSA", ["псалмы"] = "PSA", ["псалтирь"] = "PSA",
        ["прит"] = "PRO", ["притч"] = "PRO", ["притчи"] = "PRO",
        ["еккл"] = "ECC", ["эккл"] = "ECC", ["экклезиаст"] = "ECC", ["экклезиаста"] = "ECC",
        ["песн"] = "SNG", ["пес"] = "SNG", ["песня соломона"] = "SNG", ["песнь песней"] = "SNG",
        ["ис"] = "ISA", ["иса"] = "ISA", ["исайя"] = "ISA", ["исаия"] = "ISA", ["иер"] = "JER", ["иеремия"] = "JER",
        ["плач"] = "LAM", ["иез"] = "EZK", ["иезекииль"] = "EZK", ["дан"] = "DAN", ["даниил"] = "DAN",
        ["ос"] = "HOS", ["осия"] = "HOS", ["иоил"] = "JOL", ["иоиль"] = "JOL", ["ам"] = "AMO", ["амос"] = "AMO",
        ["авд"] = "OBA", ["авдия"] = "OBA", ["ион"] = "JON", ["иона"] = "JON", ["ионы"] = "JON",
        ["мих"] = "MIC", ["михей"] = "MIC", ["михея"] = "MIC", ["наум"] = "NAM",
        ["авв"] = "HAB", ["аввакум"] = "HAB", ["аввакума"] = "HAB",
        ["соф"] = "ZEP", ["софония"] = "ZEP", ["софонии"] = "ZEP", ["агг"] = "HAG", ["аггея"] = "HAG",
        ["зах"] = "ZEC", ["захария"] = "ZEC", ["захарии"] = "ZEC", ["мал"] = "MAL", ["малахия"] = "MAL", ["малахии"] = "MAL",
        ["мф"] = "MAT", ["матф"] = "MAT", ["матфея"] = "MAT", ["мк"] = "MRK", ["мар"] = "MRK", ["марка"] = "MRK",
        ["лк"] = "LUK", ["лук"] = "LUK", ["луки"] = "LUK", ["ин"] = "JHN", ["иоан"] = "JHN", ["иоанна"] = "JHN",
        ["деян"] = "ACT", ["деяния"] = "ACT", ["иак"] = "JAS", ["иаков"] = "JAS", ["иакова"] = "JAS",
        ["1 пет"] = "1PE", ["1пет"] = "1PE", ["1 петра"] = "1PE", ["2 пет"] = "2PE", ["2пет"] = "2PE", ["2 петра"] = "2PE",
        ["1 ин"] = "1JN", ["1ин"] = "1JN", ["1 иоан"] = "1JN", ["1 иоанна"] = "1JN",
        ["2 ин"] = "2JN", ["2ин"] = "2JN", ["2 иоан"] = "2JN", ["2 иоанна"] = "2JN",
        ["3 ин"] = "3JN", ["3ин"] = "3JN", ["3 иоан"] = "3JN", ["3 иоанна"] = "3JN",
        ["иуд"] = "JUD", ["иуда"] = "JUD", ["иуды"] = "JUD", ["рим"] = "ROM", ["римл"] = "ROM", ["римлянам"] = "ROM",
        ["1 кор"] = "1CO", ["1кор"] = "1CO", ["1 коринф"] = "1CO", ["1 коринфянам"] = "1CO",
        ["2 кор"] = "2CO", ["2кор"] = "2CO", ["2 коринф"] = "2CO", ["2 коринфянам"] = "2CO",
        ["гал"] = "GAL", ["галат"] = "GAL", ["галатам"] = "GAL", ["галатов"] = "GAL",
        ["эф"] = "EPH", ["еф"] = "EPH", ["ефесянам"] = "EPH", ["ефес"] = "EPH",
        ["флп"] = "PHP", ["фил"] = "PHP", ["филипп"] = "PHP", ["кол"] = "COL", ["колос"] = "COL",
        ["1 фес"] = "1TH", ["1фес"] = "1TH", ["1 фесс"] = "1TH", ["2 фес"] = "2TH", ["2фес"] = "2TH", ["2 фесс"] = "2TH",
        ["1 тим"] = "1TI", ["1тим"] = "1TI", ["1 тимоф"] = "1TI", ["1 тимофею"] = "1TI",
        ["2 тим"] = "2TI", ["2тим"] = "2TI", ["2 тимоф"] = "2TI", ["2 тимофею"] = "2TI",
        ["тит"] = "TIT", ["тита"] = "TIT", ["титу"] = "TIT", ["флм"] = "PHM", ["филим"] = "PHM", ["филимону"] = "PHM",
        ["евр"] = "HEB", ["евреям"] = "HEB", ["евреев"] = "HEB",
        ["откр"] = "REV", ["отк"] = "REV", ["откровение"] = "REV", ["откровения"] = "REV", ["апок"] = "REV",
    };

    // English full names — port of refs.dart _enBooks.
    private static readonly Dictionary<string, string> EnBooks = new(StringComparer.Ordinal)
    {
        ["genesis"] = "GEN", ["exodus"] = "EXO", ["leviticus"] = "LEV", ["numbers"] = "NUM", ["deuteronomy"] = "DEU",
        ["joshua"] = "JOS", ["judges"] = "JDG", ["ruth"] = "RUT", ["1 samuel"] = "1SA", ["2 samuel"] = "2SA",
        ["1 kings"] = "1KI", ["2 kings"] = "2KI", ["1 chronicles"] = "1CH", ["2 chronicles"] = "2CH",
        ["ezra"] = "EZR", ["nehemiah"] = "NEH", ["esther"] = "EST", ["job"] = "JOB", ["psalm"] = "PSA", ["psalms"] = "PSA",
        ["proverbs"] = "PRO", ["ecclesiastes"] = "ECC", ["song of solomon"] = "SNG", ["isaiah"] = "ISA",
        ["jeremiah"] = "JER", ["lamentations"] = "LAM", ["ezekiel"] = "EZK", ["daniel"] = "DAN", ["hosea"] = "HOS",
        ["joel"] = "JOL", ["amos"] = "AMO", ["obadiah"] = "OBA", ["jonah"] = "JON", ["micah"] = "MIC", ["nahum"] = "NAM",
        ["habakkuk"] = "HAB", ["zephaniah"] = "ZEP", ["haggai"] = "HAG", ["zechariah"] = "ZEC", ["malachi"] = "MAL",
        ["matthew"] = "MAT", ["mark"] = "MRK", ["luke"] = "LUK", ["john"] = "JHN", ["acts"] = "ACT", ["romans"] = "ROM",
        ["1 corinthians"] = "1CO", ["2 corinthians"] = "2CO", ["galatians"] = "GAL", ["ephesians"] = "EPH",
        ["philippians"] = "PHP", ["colossians"] = "COL", ["1 thessalonians"] = "1TH", ["2 thessalonians"] = "2TH",
        ["1 timothy"] = "1TI", ["2 timothy"] = "2TI", ["titus"] = "TIT", ["philemon"] = "PHM", ["hebrews"] = "HEB",
        ["james"] = "JAS", ["1 peter"] = "1PE", ["2 peter"] = "2PE", ["1 john"] = "1JN", ["2 john"] = "2JN",
        ["3 john"] = "3JN", ["jude"] = "JUD", ["revelation"] = "REV",
    };

    // OSIS abbreviations — port of refs.dart _osisBooks (checked after the full names).
    private static readonly Dictionary<string, string> OsisBooks = new(StringComparer.Ordinal)
    {
        ["gen"] = "GEN", ["exod"] = "EXO", ["lev"] = "LEV", ["num"] = "NUM", ["deut"] = "DEU", ["josh"] = "JOS",
        ["judg"] = "JDG", ["ruth"] = "RUT", ["1sam"] = "1SA", ["2sam"] = "2SA", ["1kgs"] = "1KI", ["2kgs"] = "2KI",
        ["1chr"] = "1CH", ["2chr"] = "2CH", ["ezra"] = "EZR", ["neh"] = "NEH", ["esth"] = "EST", ["job"] = "JOB",
        ["ps"] = "PSA", ["prov"] = "PRO", ["eccl"] = "ECC", ["song"] = "SNG", ["isa"] = "ISA", ["jer"] = "JER",
        ["lam"] = "LAM", ["ezek"] = "EZK", ["dan"] = "DAN", ["hos"] = "HOS", ["joel"] = "JOL", ["amos"] = "AMO",
        ["obad"] = "OBA", ["jonah"] = "JON", ["mic"] = "MIC", ["nah"] = "NAM", ["hab"] = "HAB", ["zeph"] = "ZEP",
        ["hag"] = "HAG", ["zech"] = "ZEC", ["mal"] = "MAL", ["matt"] = "MAT", ["mark"] = "MRK", ["luke"] = "LUK",
        ["acts"] = "ACT", ["rom"] = "ROM", ["1cor"] = "1CO", ["2cor"] = "2CO", ["gal"] = "GAL", ["eph"] = "EPH",
        ["phil"] = "PHP", ["col"] = "COL", ["1thess"] = "1TH", ["2thess"] = "2TH", ["1tim"] = "1TI", ["2tim"] = "2TI",
        ["titus"] = "TIT", ["phlm"] = "PHM", ["heb"] = "HEB", ["jas"] = "JAS", ["1pet"] = "1PE", ["2pet"] = "2PE",
        ["1john"] = "1JN", ["2john"] = "2JN", ["3john"] = "3JN", ["rev"] = "REV",
    };
}
