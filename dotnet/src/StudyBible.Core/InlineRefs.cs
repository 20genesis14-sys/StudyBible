using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace StudyBible.Core;

/// <summary>A recognized inline reference: catalog book code, chapter and start verse.</summary>
public readonly record struct InlineRef(string Book, int Chapter, int Verse, int? VerseEnd = null)
{
    public int End => VerseEnd ?? Verse;

    public override string ToString() => $"{Book} {Chapter}:{Verse}";
}

public readonly record struct RefMatch(InlineRef Ref, int Start, int End);

/// <summary>
/// Lenient in-text scanner of references inside footnote text: «Быт 1:1», «Пс 22:1»,
/// «1 Кор 15:45», «Exodus 3:3-4» — turns parallel passages into hyperlinks.
/// Port of lib/refs.dart: unlike <see cref="ReferenceParse"/> it does not validate
/// against a versification — navigation clamps to the module itself.
/// </summary>
public static class InlineRefs
{
    // Book abbreviations → catalog codes. Keys lowercase, no trailing dot.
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
        ["эсф"] = "EST", ["эсфирь"] = "EST", ["есф"] = "EST", ["есфирь"] = "EST", ["есфири"] = "EST", ["иов"] = "JOB",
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
        ["соф"] = "ZEP", ["софония"] = "ZEP", ["софонии"] = "ZEP",
        ["агг"] = "HAG", ["аггея"] = "HAG", ["зах"] = "ZEC", ["захария"] = "ZEC", ["захарии"] = "ZEC",
        ["мал"] = "MAL", ["малахия"] = "MAL", ["малахии"] = "MAL",
        ["мф"] = "MAT", ["матф"] = "MAT", ["матфея"] = "MAT", ["мк"] = "MRK", ["мар"] = "MRK", ["марка"] = "MRK",
        ["лк"] = "LUK", ["лук"] = "LUK", ["луки"] = "LUK", ["ин"] = "JHN", ["иоан"] = "JHN", ["иоанна"] = "JHN",
        ["деян"] = "ACT", ["деяния"] = "ACT", ["иак"] = "JAS", ["иаков"] = "JAS", ["иакова"] = "JAS",
        ["1 пет"] = "1PE", ["1пет"] = "1PE", ["1 петра"] = "1PE", ["2 пет"] = "2PE", ["2пет"] = "2PE", ["2 петра"] = "2PE",
        ["1 ин"] = "1JN", ["1ин"] = "1JN", ["1 иоан"] = "1JN", ["1 иоанна"] = "1JN",
        ["2 ин"] = "2JN", ["2ин"] = "2JN", ["2 иоан"] = "2JN", ["2 иоанна"] = "2JN",
        ["3 ин"] = "3JN", ["3ин"] = "3JN", ["3 иоан"] = "3JN", ["3 иоанна"] = "3JN",
        ["иуд"] = "JUD", ["иуда"] = "JUD", ["иуды"] = "JUD",
        ["рим"] = "ROM", ["римл"] = "ROM", ["римлянам"] = "ROM",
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
        // Noncanonical books of the synodal canon (data/profiles/books.tsv).
        ["тов"] = "TOB", ["товит"] = "TOB", ["товита"] = "TOB",
        ["иудф"] = "JDT", ["иудифь"] = "JDT", ["иудифи"] = "JDT",
        ["прем"] = "WIS", ["премудрости"] = "WIS", ["сир"] = "SIR", ["сирах"] = "SIR", ["сираха"] = "SIR",
        ["вар"] = "BAR", ["варух"] = "BAR", ["варуха"] = "BAR",
        ["1 мак"] = "1MA", ["1мак"] = "1MA", ["2 мак"] = "2MA", ["2мак"] = "2MA", ["3 мак"] = "3MA", ["3мак"] = "3MA",
        ["2 езд"] = "1ES", ["2езд"] = "1ES", ["3 езд"] = "2ES", ["3езд"] = "2ES",
        // «Мол ман» with a space is the only Prayer-of-Manasseh form the scanner can take:
        // the synodal abbreviation is the CamelCase МолМан, which the oracle-compatible
        // pattern (capital + lowercase letters) cannot match — the same for EpJer/PrMan.
        ["мол ман"] = "MAN",
    };

    // English names (for WEB/KJV footnotes, e.g. «Exodus 3:3-4»).
    private static readonly Dictionary<string, string> EnBooks = new(StringComparer.Ordinal)
    {
        ["genesis"] = "GEN", ["exodus"] = "EXO", ["leviticus"] = "LEV", ["numbers"] = "NUM",
        ["deuteronomy"] = "DEU", ["joshua"] = "JOS", ["judges"] = "JDG", ["ruth"] = "RUT",
        ["1 samuel"] = "1SA", ["2 samuel"] = "2SA", ["1 kings"] = "1KI", ["2 kings"] = "2KI",
        ["1 chronicles"] = "1CH", ["2 chronicles"] = "2CH", ["ezra"] = "EZR", ["nehemiah"] = "NEH",
        ["esther"] = "EST", ["job"] = "JOB", ["psalm"] = "PSA", ["psalms"] = "PSA", ["proverbs"] = "PRO",
        ["ecclesiastes"] = "ECC", ["song of solomon"] = "SNG", ["isaiah"] = "ISA", ["jeremiah"] = "JER",
        ["lamentations"] = "LAM", ["ezekiel"] = "EZK", ["daniel"] = "DAN", ["hosea"] = "HOS", ["joel"] = "JOL",
        ["amos"] = "AMO", ["obadiah"] = "OBA", ["jonah"] = "JON", ["micah"] = "MIC", ["nahum"] = "NAM",
        ["habakkuk"] = "HAB", ["zephaniah"] = "ZEP", ["haggai"] = "HAG", ["zechariah"] = "ZEC", ["malachi"] = "MAL",
        ["matthew"] = "MAT", ["mark"] = "MRK", ["luke"] = "LUK", ["john"] = "JHN", ["acts"] = "ACT",
        ["romans"] = "ROM", ["1 corinthians"] = "1CO", ["2 corinthians"] = "2CO", ["galatians"] = "GAL",
        ["ephesians"] = "EPH", ["philippians"] = "PHP", ["colossians"] = "COL",
        ["1 thessalonians"] = "1TH", ["2 thessalonians"] = "2TH", ["1 timothy"] = "1TI", ["2 timothy"] = "2TI",
        ["titus"] = "TIT", ["philemon"] = "PHM", ["hebrews"] = "HEB", ["james"] = "JAS",
        ["1 peter"] = "1PE", ["2 peter"] = "2PE", ["1 john"] = "1JN", ["2 john"] = "2JN", ["3 john"] = "3JN",
        ["jude"] = "JUD", ["revelation"] = "REV",
        ["tobit"] = "TOB", ["judith"] = "JDT", ["sirach"] = "SIR", ["baruch"] = "BAR",
        ["1 maccabees"] = "1MA", ["2 maccabees"] = "2MA", ["3 maccabees"] = "3MA",
        ["1 esdras"] = "1ES", ["2 esdras"] = "2ES",
    };

    // OSIS abbreviations — language-independent xrefs-layer references (ADR 0023).
    // Checked after full names so they do not shadow them (job/acts/mark…).
    private static readonly Dictionary<string, string> OsisBooks = new(StringComparer.Ordinal)
    {
        ["gen"] = "GEN", ["exod"] = "EXO", ["lev"] = "LEV", ["num"] = "NUM", ["deut"] = "DEU",
        ["josh"] = "JOS", ["judg"] = "JDG", ["ruth"] = "RUT", ["1sam"] = "1SA", ["2sam"] = "2SA",
        ["1kgs"] = "1KI", ["2kgs"] = "2KI", ["1chr"] = "1CH", ["2chr"] = "2CH", ["ezra"] = "EZR",
        ["neh"] = "NEH", ["esth"] = "EST", ["job"] = "JOB", ["ps"] = "PSA", ["prov"] = "PRO",
        ["eccl"] = "ECC", ["song"] = "SNG", ["isa"] = "ISA", ["jer"] = "JER", ["lam"] = "LAM",
        ["ezek"] = "EZK", ["dan"] = "DAN", ["hos"] = "HOS", ["joel"] = "JOL", ["amos"] = "AMO",
        ["obad"] = "OBA", ["jonah"] = "JON", ["mic"] = "MIC", ["nah"] = "NAM", ["hab"] = "HAB",
        ["zeph"] = "ZEP", ["hag"] = "HAG", ["zech"] = "ZEC", ["mal"] = "MAL", ["matt"] = "MAT",
        ["mark"] = "MRK", ["luke"] = "LUK", ["acts"] = "ACT", ["rom"] = "ROM", ["1cor"] = "1CO",
        ["2cor"] = "2CO", ["gal"] = "GAL", ["eph"] = "EPH", ["phil"] = "PHP", ["col"] = "COL",
        ["1thess"] = "1TH", ["2thess"] = "2TH", ["1tim"] = "1TI", ["2tim"] = "2TI", ["titus"] = "TIT",
        ["phlm"] = "PHM", ["heb"] = "HEB", ["jas"] = "JAS", ["1pet"] = "1PE", ["2pet"] = "2PE",
        ["1john"] = "1JN", ["2john"] = "2JN", ["3john"] = "3JN", ["rev"] = "REV",
        ["tob"] = "TOB", ["jdt"] = "JDT", ["wis"] = "WIS", ["sir"] = "SIR",
        ["bar"] = "BAR", ["1macc"] = "1MA", ["2macc"] = "2MA", ["3macc"] = "3MA",
        ["1esd"] = "1ES", ["2esd"] = "2ES",
    };

    // «Book Ch:V» pattern: a letter prefix (1-3 words, allowing a leading digit and
    // space), then chapter, colon, verse or range. The verse-part letter («1:1a») is
    // inside the link highlight; navigation goes to the whole verse.
    private static readonly Regex Pattern = new(
        "((?:[1-4]\\s*)?(?:[A-ZА-ЯЁ][a-zа-яё\\.]*(?:\\s+[a-zа-яё\\.]+){0,2}))\\s+(\\d{1,3})\\s*[:：,]\\s*(\\d{1,3}[a-e]?)(?:\\s*[-–—]\\s*(\\d{1,3}[a-e]?))?",
        RegexOptions.Compiled);

    private static readonly Regex SegmentLetter = new("[a-e]$", RegexOptions.Compiled);

    private static string? BookOf(string raw)
    {
        var s = raw.Trim().ToLowerInvariant();
        s = Regex.Replace(s, "\\.$", "");
        s = Regex.Replace(s, "\\s+", " ");
        return RuBooks.TryGetValue(s, out var ru) ? ru
            : EnBooks.TryGetValue(s, out var en) ? en
            : OsisBooks.TryGetValue(s, out var osis) ? osis
            : null;
    }

    /// <summary>Find all «Book Ch:V» references in text (duplicates and bounds unchecked —
    /// navigation clamps to the catalog and chapter count of the module itself).</summary>
    public static List<RefMatch> FindRefs(string text)
    {
        var outList = new List<RefMatch>();
        foreach (Match m in Pattern.Matches(text))
        {
            var book = BookOf(m.Groups[1].Value);
            if (book is null)
            {
                continue;
            }
            var ch = int.TryParse(m.Groups[2].Value, out var c) ? c : 0;
            // The verse-part letter (1:1a) stays in the highlight, cut off for navigation.
            var vs = int.TryParse(SegmentLetter.Replace(m.Groups[3].Value, ""), out var v) ? v : 0;
            int? ve = m.Groups[4].Success && int.TryParse(SegmentLetter.Replace(m.Groups[4].Value, ""), out var e) ? e : null;
            if (ch <= 0 || vs <= 0)
            {
                continue;
            }
            outList.Add(new RefMatch(new InlineRef(book, ch, vs, ve), m.Index, m.Index + m.Length));
        }
        return outList;
    }

    /// <summary>
    /// Rewrite book names in references of <paramref name="text"/> through
    /// <paramref name="bookName"/> (code → «Лев»/«Lev» by UI language); numbers, ranges
    /// and punctuation stay as in the original. Applies to layer x-references arriving
    /// with OSIS book names (ADR 0023).
    /// </summary>
    public static string LocalizeRefs(string text, Func<string, string> bookName)
    {
        var buf = new StringBuilder();
        var pos = 0;
        foreach (Match m in Pattern.Matches(text))
        {
            var book = BookOf(m.Groups[1].Value);
            if (book is null)
            {
                continue;
            }
            buf.Append(text, pos, m.Index - pos);
            buf.Append(bookName(book));
            var nameEnd = m.Index + m.Groups[1].Length;
            buf.Append(text, nameEnd, m.Index + m.Length - nameEnd);
            pos = m.Index + m.Length;
        }
        buf.Append(text, pos, text.Length - pos);
        return buf.ToString();
    }

    // Whole-query reference pattern for the search omnibox: case-insensitively recognizes
    // «Ин 3:16», «ин 3 16», «Быт 1», «1Кор 13:4-7», «John 3:16». Verse defaults to 1.
    private static readonly Regex QueryRefPattern = new(
        "^\\s*((?:[1-4]\\s*)?[A-Za-zА-Яа-яЁё\\.]+(?:\\s+[A-Za-zА-Яа-яЁё\\.]+){0,2})\\s+(\\d{1,3})(?:\\s*[:：,\\.\\s]\\s*(\\d{1,3}[a-e]?)(?:\\s*[-–—]\\s*(\\d{1,3}[a-e]?))?)?\\s*$",
        RegexOptions.Compiled);

    /// <summary>Recognize a biblical reference typed whole into the search box.</summary>
    public static InlineRef? ParseQueryRef(string query)
    {
        var m = QueryRefPattern.Match(query);
        if (m.Success)
        {
            var book = BookOf(m.Groups[1].Value);
            var ch = int.TryParse(m.Groups[2].Value, out var c) ? c : 0;
            if (book is not null && ch > 0)
            {
                var rawVs = m.Groups[3].Success ? m.Groups[3].Value : null;
                var vs = rawVs is null ? 1 : int.TryParse(SegmentLetter.Replace(rawVs, ""), out var v) ? v : 0;
                int? ve = m.Groups[4].Success && int.TryParse(SegmentLetter.Replace(m.Groups[4].Value, ""), out var e) ? e : null;
                if (vs > 0)
                {
                    return new InlineRef(book, ch, vs, ve);
                }
            }
        }
        var trimmed = query.Trim();
        var refs = FindRefs(trimmed);
        if (refs.Count == 1 && refs[0].Start == 0 && refs[0].End == trimmed.Length)
        {
            return refs[0].Ref;
        }
        return null;
    }
}
