using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace StudyBible.Core;

/// <summary>Reference point: book, then optional chapter and verse.</summary>
public readonly struct Point : IEquatable<Point>, IComparable<Point>
{
    public readonly BookCode Book;
    public readonly ushort? Chapter;
    public readonly ushort? Verse;

    public Point(BookCode book, ushort? chapter, ushort? verse)
    {
        Book = book;
        Chapter = chapter;
        Verse = verse;
    }

    internal VerseKey? Key() =>
        Chapter is { } c && Verse is { } v ? new VerseKey(Book, c, v) : null;

    public bool Equals(Point other) => Book.Equals(other.Book) && Chapter == other.Chapter && Verse == other.Verse;

    public override bool Equals(object? obj) => obj is Point other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Book, Chapter, Verse);

    public int CompareTo(Point other)
    {
        var c = Book.CompareTo(other.Book);
        if (c != 0) return c;
        c = CompareNullable(Chapter, other.Chapter);
        if (c != 0) return c;
        return CompareNullable(Verse, other.Verse);
    }

    private static int CompareNullable(ushort? a, ushort? b)
    {
        // Rust Option ordering: None < Some.
        if (a is null && b is null) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        return a.Value.CompareTo(b.Value);
    }

    public static bool operator <(Point a, Point b) => a.CompareTo(b) < 0;

    public static bool operator >(Point a, Point b) => a.CompareTo(b) > 0;

    public static bool operator ==(Point a, Point b) => a.Equals(b);

    public static bool operator !=(Point a, Point b) => !a.Equals(b);
}

/// <summary>A reference in a specific versification: a point or a range.</summary>
public sealed class Reference
{
    public required string VersificationKey { get; init; }

    public required Point Start { get; init; }

    public Point? End { get; init; }

    /// <summary>The same reference in versification <paramref name="to"/> (via org).
    /// A chapter without a verse converts by its first verse.</summary>
    public Reference? Convert(Versification from, Versification to)
    {
        Point? MapPoint(Point p, bool last)
        {
            if (p.Chapter is not { } chapter)
            {
                return p;
            }
            var verse = p.Verse ?? 1;
            var keys = from.Convert(to, new VerseKey(p.Book, chapter, verse));
            var k = last ? (keys.Count > 0 ? keys[^1] : (VerseKey?)null) : (keys.Count > 0 ? keys[0] : (VerseKey?)null);
            if (k is null)
            {
                return null;
            }
            return new Point(k.Value.Book, k.Value.Chapter, p.Verse is null ? null : k.Value.Verse);
        }

        var start = MapPoint(Start, false);
        if (start is null)
        {
            return null;
        }
        Point? end;
        if (End is { } e)
        {
            end = MapPoint(e, true);
            if (end is null)
            {
                return null;
            }
        }
        else if (Start.Verse is not null)
        {
            var last = MapPoint(Start, true);
            if (last is null)
            {
                return null;
            }
            end = !last.Value.Equals(start.Value) ? last : null;
        }
        else
        {
            end = null;
        }
        return new Reference { VersificationKey = to.Name, Start = start.Value, End = end };
    }

    /// <summary>
    /// Inclusive verse bounds within <paramref name="chapter"/>. The chapter is
    /// assumed already inside the reference. <paramref name="open"/> applies when no
    /// verse is named: 1 for reading, 0 for speaking superscriptions.
    /// </summary>
    public (ushort Lo, ushort Hi) VerseBounds(ushort chapter, ushort open)
    {
        var first = Start.Chapter ?? chapter;
        var last = End?.Chapter ?? first;
        var lo = chapter == first ? Start.Verse ?? open : open;
        ushort hi;
        if (chapter != last)
        {
            hi = ushort.MaxValue;
        }
        else if (End is { } end)
        {
            hi = end.Verse ?? ushort.MaxValue;
        }
        else
        {
            hi = Start.Verse ?? ushort.MaxValue;
        }
        return (lo, hi);
    }

    /// <summary>OSIS notation: <c>John.3.16</c>, <c>John.3.16-John.3.18</c>, <c>Ps.22</c>, <c>Ruth</c>.</summary>
    public string Osis(BookCatalog catalog)
    {
        string One(Point p)
        {
            var s = catalog.ByCode(p.Book)?.Osis ?? p.Book.AsString();
            var sb = new StringBuilder(s);
            if (p.Chapter is { } c)
            {
                sb.Append('.').Append(c);
            }
            if (p.Verse is { } v)
            {
                sb.Append('.').Append(v);
            }
            return sb.ToString();
        }

        return End is { } e ? $"{One(Start)}-{One(e)}" : One(Start);
    }
}

/// <summary>Reference parse errors.</summary>
public abstract class ParseError : Exception
{
    private ParseError(string message) : base(message)
    {
    }

    public sealed class Empty : ParseError
    {
        public Empty() : base("пустая ссылка")
        {
        }
    }

    public sealed class UnknownBook : ParseError
    {
        public UnknownBook(string book) : base($"неизвестная книга «{book}»") => Book = book;

        public string Book { get; }
    }

    public sealed class BookNotInVersification : ParseError
    {
        public BookNotInVersification(string book) : base($"книги {book} нет в версификации") => Book = book;

        public string Book { get; }
    }

    public sealed class Syntax : ParseError
    {
        public Syntax(string input) : base($"не удалось разобрать «{input}»") => Input = input;

        public string Input { get; }
    }

    public sealed class OutOfRange : ParseError
    {
        public OutOfRange(string input) : base($"нет такого места: {input}") => Input = input;

        public string Input { get; }
    }
}

/// <summary>
/// Parses references like <c>Ин 3:16</c>, <c>1 Кор. 3:16-18</c>, <c>Мф 5–7</c>,
/// <c>Пс 22</c> honouring the name profile and versification.
/// Port of reference.rs, the strict validating counterpart of the lenient
/// in-text scanner (<see cref="InlineRefs"/>).
/// </summary>
public static class ReferenceParse
{
    private static readonly char[] Dashes = { '-', '–', '—' };

    public static Reference Parse(string inputRaw, NameProfile profile, Versification versification, BookCatalog catalog)
    {
        var input = inputRaw.Trim();
        if (input.Length == 0)
        {
            throw new ParseError.Empty();
        }
        // Book name: optional leading digits, then everything up to the first digit.
        var lead = 0;
        while (lead < input.Length && (char.IsAsciiDigit(input[lead]) || char.IsWhiteSpace(input[lead])))
        {
            lead++;
        }
        var split = input.Length;
        for (var i = lead; i < input.Length; i++)
        {
            if (char.IsAsciiDigit(input[i]))
            {
                split = i;
                break;
            }
        }
        var name = input.Substring(0, split).Trim().TrimEnd('.');
        var restRaw = input.Substring(split);
        var book = catalog.Lookup(profile, name)?.Code
            ?? throw new ParseError.UnknownBook(name);
        if (!versification.HasBook(book))
        {
            throw new ParseError.BookNotInVersification(name);
        }
        var singleChapter = versification.ChapterCount(book) == 1;
        ParseError.Syntax Syntax() => new(input);

        var rest = new string(restRaw.Where(c => !char.IsWhiteSpace(c)).ToArray());
        Point MakePoint(ushort? c, ushort? v) => new(book, c, v);
        if (rest.Length == 0)
        {
            return new Reference { VersificationKey = versification.Name, Start = MakePoint(null, null), End = null };
        }
        var dashIdx = rest.IndexOfAny(Dashes);
        string first;
        string? second;
        if (dashIdx >= 0)
        {
            first = rest.Substring(0, dashIdx);
            second = rest.Substring(dashIdx + 1);
        }
        else
        {
            first = rest;
            second = null;
        }
        var cv = ChapterVerse(first) ?? throw Syntax();
        ushort c;
        ushort? v;
        if (singleChapter && cv.Verse is null)
        {
            c = 1;
            v = cv.Chapter;
        }
        else
        {
            c = cv.Chapter;
            v = cv.Verse;
        }
        var start = MakePoint(c, v);
        Point? end = null;
        if (second is not null)
        {
            var ab = ChapterVerse(second) ?? throw Syntax();
            var (a, b) = (ab.Chapter, ab.Verse);
            if (v is not null && b is null)
            {
                end = MakePoint(c, a);
            }
            else if (b is not null)
            {
                end = MakePoint(a, b);
            }
            else
            {
                end = MakePoint(a, null);
            }
        }
        if (end is { } ep && ep < start)
        {
            throw Syntax();
        }
        foreach (var p in end is null ? new[] { start } : new[] { start, end.Value })
        {
            var ok = (p.Chapter, p.Verse) switch
            {
                ({ } cc, null) => versification.LastVerse(book, cc) is not null,
                (not null, not null) => versification.Contains(new VerseKey(book, p.Chapter!.Value, p.Verse!.Value)),
                _ => true,
            };
            if (!ok)
            {
                throw new ParseError.OutOfRange(input);
            }
        }
        return new Reference { VersificationKey = versification.Name, Start = start, End = end };
    }

    private static (ushort Chapter, ushort? Verse)? ChapterVerse(string s)
    {
        var sepIdx = s.IndexOfAny(new[] { ':', '.' });
        if (sepIdx >= 0)
        {
            if (!ushort.TryParse(s.Substring(0, sepIdx), out var c) ||
                !ushort.TryParse(s.Substring(sepIdx + 1), out var v))
            {
                return null;
            }
            return (c, v);
        }
        return ushort.TryParse(s, out var only) ? (only, null) : null;
    }
}
