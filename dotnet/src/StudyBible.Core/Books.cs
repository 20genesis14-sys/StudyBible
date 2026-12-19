using System;
using System.Collections.Generic;
using System.Linq;

namespace StudyBible.Core;

/// <summary>Paratext/USFM book code (<c>GEN</c>, <c>1SA</c>, <c>PS2</c>…). Used in versifications.</summary>
public readonly struct BookCode : IEquatable<BookCode>, IComparable<BookCode>
{
    private readonly string _code;

    private BookCode(string code) => _code = code;

    public static bool TryCreate(string? code, out BookCode result)
    {
        result = default;
        if (code is null || code.Length != 3)
        {
            return false;
        }
        foreach (var c in code)
        {
            var ok = (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9');
            if (!ok)
            {
                return false;
            }
        }
        result = new BookCode(code);
        return true;
    }

    public static BookCode Create(string code) =>
        TryCreate(code, out var r) ? r : throw new ArgumentException($"book code: {code}");

    public string AsString() => _code ?? string.Empty;

    public override string ToString() => AsString();

    public bool Equals(BookCode other) => string.Equals(AsString(), other.AsString(), StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is BookCode other && Equals(other);

    public override int GetHashCode() => AsString().GetHashCode();

    public int CompareTo(BookCode other) => string.CompareOrdinal(AsString(), other.AsString());

    public static bool operator ==(BookCode a, BookCode b) => a.Equals(b);

    public static bool operator !=(BookCode a, BookCode b) => !a.Equals(b);
}

/// <summary>Name and abbreviation profile of the catalog.</summary>
public enum NameProfile
{
    /// <summary>Synodal translation.</summary>
    Synodal = 0,
    /// <summary>Modern book-name layout.</summary>
    Modern = 1,
    English = 2,
}

/// <summary>Book ordering.</summary>
public enum BookOrder
{
    /// <summary>Main canon list order (66 books).</summary>
    List,
    /// <summary>Synodal edition order (77 books).</summary>
    Synodal,
}

public sealed class Book
{
    internal Book(string osis, BookCode code, bool canonical, ushort? orderList, ushort? orderSyn,
        (string Name, string Abbr) syn, (string Name, string Abbr) mod, (string Name, string Abbr) en)
    {
        Osis = osis;
        Code = code;
        Canonical = canonical;
        OrderList = orderList;
        OrderSyn = orderSyn;
        _names = new[] { syn, mod, en };
    }

    private readonly (string Name, string Abbr)[] _names;

    public string Osis { get; }

    public BookCode Code { get; }

    public bool Canonical { get; }

    public ushort? OrderList { get; }

    public ushort? OrderSyn { get; }

    /// <summary>Full name in the profile; empty when the book is absent in that profile.</summary>
    public string Name(NameProfile profile) => _names[(int)profile].Name;

    public string Abbr(NameProfile profile) => _names[(int)profile].Abbr;

    public ushort? Order(BookOrder order) => order == BookOrder.List ? OrderList : OrderSyn;
}

/// <summary>Books, canon and name profiles. Data — <c>data/profiles/books.tsv</c>.</summary>
public sealed class BookCatalog
{
    private readonly List<Book> _books;
    private readonly Dictionary<BookCode, int> _byCode = new();
    private readonly Dictionary<string, int> _byOsis = new(StringComparer.Ordinal);
    private readonly Dictionary<(NameProfile, string), int> _byName = new();

    private BookCatalog(List<Book> books) => _books = books;

    /// <summary>Lookup key of a name: case, spaces, dots and <c>ё</c> are not significant.</summary>
    internal static string NameKey(string s)
    {
        var filtered = new string(s.Where(c => !char.IsWhiteSpace(c) && c != '.').ToArray());
        return filtered.ToLowerInvariant().Replace('ё', 'е');
    }

    private static readonly Lazy<BookCatalog> BuiltinLazy = new(() =>
        Parse(EmbeddedData.Text("StudyBible.Data.books.tsv")));

    /// <summary>Built-in catalog from <c>data/profiles/books.tsv</c>.</summary>
    public static BookCatalog Builtin => BuiltinLazy.Value;

    public static BookCatalog Parse(string tsv)
    {
        var lines = tsv.Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0)
        {
            throw new FormatException("пустой файл");
        }
        var header = lines[0].TrimEnd('\r').Split('\t');
        int Col(string name)
        {
            var i = Array.IndexOf(header, name);
            return i >= 0 ? i : throw new FormatException($"нет столбца {name}");
        }

        var c = new[]
        {
            Col("osis"), Col("usfm"), Col("canon"), Col("order_list"), Col("order_syn"),
            Col("name_syn"), Col("abbr_syn"), Col("name_en"), Col("abbr_en"),
            Col("name_mod"), Col("abbr_mod"),
        };
        var cat = new BookCatalog(new List<Book>());
        foreach (var rawLine in lines.Skip(1))
        {
            var line = rawLine.TrimEnd('\r');
            var f = line.Split('\t');
            string Get(int i) => c[i] < f.Length ? f[c[i]] : string.Empty;
            ushort? Num(int i) => ushort.TryParse(Get(i), out var n) ? n : null;
            if (!BookCode.TryCreate(Get(1), out var code))
            {
                throw new FormatException($"код книги: {line}");
            }
            var canonical = Get(2) switch
            {
                "canonical" => true,
                "noncanonical" => false,
                var other => throw new FormatException($"canon: {other}"),
            };
            var book = new Book(Get(0), code, canonical, Num(3), Num(4),
                (Get(5), Get(6)), (Get(9), Get(10)), (Get(7), Get(8)));
            var idx = cat._books.Count;
            if (cat._byCode.ContainsKey(code) || cat._byOsis.ContainsKey(book.Osis))
            {
                throw new FormatException($"повтор книги: {line}");
            }
            cat._byCode[code] = idx;
            cat._byOsis[book.Osis] = idx;
            foreach (var p in new[] { NameProfile.Synodal, NameProfile.Modern, NameProfile.English })
            {
                foreach (var s in new[] { book.Name(p), book.Abbr(p) }.Where(x => x.Length > 0))
                {
                    var key = (p, NameKey(s));
                    if (cat._byName.TryGetValue(key, out var prev) && prev != idx)
                    {
                        throw new FormatException(
                            $"неоднозначное название «{s}» в {p}: {cat._books[prev].Osis} и {book.Osis}");
                    }
                    cat._byName[key] = idx;
                }
            }
            cat._books.Add(book);
        }
        return cat;
    }

    public IReadOnlyList<Book> Books => _books;

    public Book? ByCode(BookCode code) => _byCode.TryGetValue(code, out var i) ? _books[i] : null;

    public Book? ByOsis(string osis) => _byOsis.TryGetValue(osis, out var i) ? _books[i] : null;

    /// <summary>Book by profile name or abbreviation; OSIS and USFM codes are accepted in any profile.</summary>
    public Book? Lookup(NameProfile profile, string name)
    {
        var key = NameKey(name);
        if (_byName.TryGetValue((profile, key), out var i))
        {
            return _books[i];
        }
        return _books.FirstOrDefault(b => NameKey(b.Osis) == key || NameKey(b.Code.AsString()) == key);
    }

    /// <summary>Books in the given order; books without a place in that order are skipped.</summary>
    public List<Book> Ordered(BookOrder order) =>
        _books.Where(b => b.Order(order).HasValue).OrderBy(b => b.Order(order)!.Value).ToList();
}
