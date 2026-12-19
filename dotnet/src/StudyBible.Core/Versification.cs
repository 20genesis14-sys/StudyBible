using System;
using System.Collections.Generic;
using System.Linq;

namespace StudyBible.Core;

/// <summary>A verse key: book, chapter, verse and letter segment
/// (<c>1:1a</c> → segment 1): 0 = whole verse, 1..26 = a..z.</summary>
public readonly struct VerseKey : IEquatable<VerseKey>, IComparable<VerseKey>
{
    public readonly BookCode Book;
    public readonly ushort Chapter;
    public readonly ushort Verse;
    public readonly byte Segment;

    public VerseKey(BookCode book, ushort chapter, ushort verse) : this(book, chapter, verse, 0)
    {
    }

    public VerseKey(BookCode book, ushort chapter, ushort verse, byte segment)
    {
        Book = book;
        Chapter = chapter;
        Verse = verse;
        Segment = segment;
    }

    public VerseKey WithSegment(byte segment) => new(Book, Chapter, Verse, segment);

    public VerseKey WholeVerse() => new(Book, Chapter, Verse, 0);

    /// <summary><c>GEN 1:1</c>, <c>GEN 1:1a</c>; the segment is one lowercase letter after the number.</summary>
    public static bool TryParse(string? s, out VerseKey key)
    {
        key = default;
        if (s is null)
        {
            return false;
        }
        var trimmed = s.Trim();
        var sp = trimmed.IndexOf(' ');
        if (sp < 0)
        {
            return false;
        }
        var book = trimmed.Substring(0, sp);
        var cv = trimmed.Substring(sp + 1).Trim();
        var colon = cv.IndexOf(':');
        if (colon < 0)
        {
            return false;
        }
        var cPart = cv.Substring(0, colon);
        var vPart = cv.Substring(colon + 1);
        var digits = 0;
        while (digits < vPart.Length && char.IsAsciiDigit(vPart[digits]))
        {
            digits++;
        }
        byte seg = 0;
        if (digits < vPart.Length && vPart[digits] >= 'a' && vPart[digits] <= 'z')
        {
            seg = (byte)(vPart[digits] - 'a' + 1);
        }
        var numPart = new string(vPart.TakeWhile(char.IsAsciiDigit).ToArray());
        if (!BookCode.TryCreate(book, out var b) ||
            !ushort.TryParse(cPart, out var ch) ||
            !ushort.TryParse(numPart, out var v))
        {
            return false;
        }
        key = new VerseKey(b, ch, v, seg);
        return true;
    }

    public static VerseKey Parse(string s) =>
        TryParse(s, out var k) ? k : throw new FormatException($"verse key: {s}");

    public override string ToString()
    {
        var s = $"{Book} {Chapter}:{Verse}";
        return Segment > 0 ? s + (char)('a' + Segment - 1) : s;
    }

    public bool Equals(VerseKey other) =>
        Book.Equals(other.Book) && Chapter == other.Chapter && Verse == other.Verse && Segment == other.Segment;

    public override bool Equals(object? obj) => obj is VerseKey other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Book, Chapter, Verse, Segment);

    public int CompareTo(VerseKey other)
    {
        var c = Book.CompareTo(other.Book);
        if (c != 0) return c;
        c = Chapter.CompareTo(other.Chapter);
        if (c != 0) return c;
        c = Verse.CompareTo(other.Verse);
        if (c != 0) return c;
        return Segment.CompareTo(other.Segment);
    }

    public static bool operator ==(VerseKey a, VerseKey b) => a.Equals(b);

    public static bool operator !=(VerseKey a, VerseKey b) => !a.Equals(b);
}

/// <summary>
/// Hand-curated verse mapping overrides (<c>data/versification/verse_map.tsv</c>).
/// The .vrs maps are automatic; where they lie or miss a case, the curated file
/// wins: <c>SRC DST SRC_REF DST_REF</c> (several lines — several targets).
/// </summary>
public sealed class VerseMap
{
    private readonly Dictionary<(string Src, string Dst), Dictionary<VerseKey, List<VerseKey>>> _map = new();

    private static readonly Lazy<VerseMap> BuiltinLazy = new(() =>
        Parse(EmbeddedData.Text("StudyBible.Data.verse_map.tsv")));

    public static VerseMap Builtin => BuiltinLazy.Value;

    public static VerseMap Empty { get; } = new();

    public static VerseMap Parse(string text)
    {
        var m = new VerseMap();
        var lines = text.Split('\n');
        for (var n = 0; n < lines.Length; n++)
        {
            var raw = lines[n];
            var hash = raw.IndexOf('#');
            var line = (hash >= 0 ? raw.Substring(0, hash) : raw).Trim();
            if (line.Length == 0)
            {
                continue;
            }
            FormatException Err() => new($"verse_map.tsv:{n + 1}: {raw}");
            var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 6)
            {
                throw Err();
            }
            if (!VerseKey.TryParse($"{f[2]} {f[3]}", out var s) ||
                !VerseKey.TryParse($"{f[4]} {f[5]}", out var d))
            {
                throw Err();
            }
            var pair = (f[0], f[1]);
            if (!m._map.TryGetValue(pair, out var inner))
            {
                inner = new Dictionary<VerseKey, List<VerseKey>>();
                m._map[pair] = inner;
            }
            if (!inner.TryGetValue(s, out var list))
            {
                list = new List<VerseKey>();
                inner[s] = list;
            }
            PushUnique(list, d);
        }
        return m;
    }

    /// <summary>Number of versification pairs with overrides (audit/tests).</summary>
    public int PairCount => _map.Count;

    internal List<VerseKey>? Lookup(string from, string to, VerseKey k) =>
        _map.TryGetValue((from, to), out var inner) && inner.TryGetValue(k, out var v) ? v : null;

    internal static void PushUnique(List<VerseKey> v, VerseKey k)
    {
        if (!v.Contains(k))
        {
            v.Add(k);
        }
    }
}

/// <summary>
/// Versification — data in Paratext <c>.vrs</c> format (<c>data/versification/</c>).
/// Mappings describe the move «this versification → org». Verse 0 is a superscription.
/// Unequal ranges (<c>PSA 89:2-6 = PSA 90:1-6</c>) are matched in order, surplus
/// verses of the long side go to the last verse of the short one.
/// </summary>
public sealed class Versification
{
    private readonly string _name;
    private readonly Dictionary<BookCode, List<ushort>> _chapters = new();
    private readonly Dictionary<VerseKey, List<VerseKey>> _toOrg = new();
    private readonly Dictionary<VerseKey, List<VerseKey>> _fromOrg = new();
    private readonly List<string> _skipped = new();

    private Versification(string name) => _name = name;

    /// <summary>Built-in Paratext versifications.</summary>
    public static readonly string[] BuiltinNames = { "org", "eng", "lxx", "vul", "rso", "rsc" };

    private static readonly Dictionary<string, Lazy<Versification>> Builtins =
        BuiltinNames.ToDictionary(n => n, n => new Lazy<Versification>(() =>
            Parse(n, EmbeddedData.Text($"StudyBible.Data.{n}.vrs"))));

    public static Versification? Builtin(string name) =>
        Builtins.TryGetValue(name, out var lazy) ? lazy.Value : null;

    public static Versification Parse(string name, string text)
    {
        var v = new Versification(name);
        var lines = text.Split('\n');
        for (var n = 0; n < lines.Length; n++)
        {
            var raw = lines[n];
            var hash = raw.IndexOf('#');
            var line = (hash >= 0 ? raw.Substring(0, hash) : raw).Trim();
            if (line.Length == 0 || !(char.IsAsciiDigit(line[0]) || (line[0] >= 'A' && line[0] <= 'Z')))
            {
                continue;
            }
            FormatException Err() => new($"{name}.vrs:{n + 1}: {raw}");
            var eq = line.IndexOf('=');
            if (eq >= 0)
            {
                var lhs = line.Substring(0, eq);
                var rhs = line.Substring(eq + 1);
                var l = Expand(lhs);
                var r = Expand(rhs);
                if (l is null || r is null)
                {
                    // A distorted mapping (e.g. «DAG 3:52-23» in vul.vrs) is skipped and
                    // recorded — better than failing the whole versification.
                    v._skipped.Add(Err().Message);
                    continue;
                }
                for (var i = 0; i < Math.Max(l.Count, r.Count); i++)
                {
                    var a = l[Math.Min(i, l.Count - 1)];
                    var b = r[Math.Min(i, r.Count - 1)];
                    if (!v._toOrg.TryGetValue(a, out var ta))
                    {
                        ta = new List<VerseKey>();
                        v._toOrg[a] = ta;
                    }
                    VerseMap.PushUnique(ta, b);
                    if (!v._fromOrg.TryGetValue(b, out var fb))
                    {
                        fb = new List<VerseKey>();
                        v._fromOrg[b] = fb;
                    }
                    VerseMap.PushUnique(fb, a);
                }
            }
            else
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || !BookCode.TryCreate(parts[0], out var book))
                {
                    throw Err();
                }
                var sizes = new List<ushort>();
                var bad = false;
                foreach (var p in parts.Skip(1))
                {
                    var colon = p.IndexOf(':');
                    if (colon < 0 || !ushort.TryParse(p.Substring(colon + 1), out var size))
                    {
                        bad = true;
                        break;
                    }
                    sizes.Add(size);
                }
                if (bad)
                {
                    throw Err();
                }
                v._chapters[book] = sizes;
            }
        }
        return v;
    }

    public string Name => _name;

    /// <summary>Mapping lines skipped at parse time (source audit).</summary>
    public IReadOnlyList<string> Skipped => _skipped;

    public ushort? ChapterCount(BookCode book) =>
        _chapters.TryGetValue(book, out var c) ? (ushort)c.Count : null;

    public ushort? LastVerse(BookCode book, ushort chapter)
    {
        if (chapter == 0 || !_chapters.TryGetValue(book, out var sizes) || chapter > sizes.Count)
        {
            return null;
        }
        return sizes[chapter - 1];
    }

    public bool HasBook(BookCode book) => _chapters.ContainsKey(book);

    public bool Contains(VerseKey k) =>
        LastVerse(k.Book, k.Chapter) is { } max && k.Verse >= 1 && k.Verse <= max;

    /// <summary>Org verses for a verse of this versification (identity without a mapping).</summary>
    public List<VerseKey> ToOrg(VerseKey k) =>
        _toOrg.TryGetValue(k, out var v) ? new List<VerseKey>(v) : new List<VerseKey> { k };

    /// <summary>Verses of this versification for an org verse.</summary>
    public List<VerseKey> FromOrg(VerseKey k)
    {
        if (_fromOrg.TryGetValue(k, out var v))
        {
            return new List<VerseKey>(v);
        }
        return _toOrg.ContainsKey(k) ? new List<VerseKey>() : new List<VerseKey> { k };
    }

    /// <summary>Convert a verse between versifications via org.</summary>
    public List<VerseKey> Convert(Versification to, VerseKey k) => ConvertMapped(to, k, VerseMap.Builtin);

    /// <summary>
    /// <see cref="Convert"/> with an explicit override map (tests, future module verse maps).
    /// .vrs mappings operate on whole verses, so the segment does not take part in the lookup:
    /// the verse is mapped whole and the source segment carries over to every result
    /// whose own segment is unset.
    /// </summary>
    public List<VerseKey> ConvertMapped(Versification to, VerseKey k, VerseMap map)
    {
        var seg = k.Segment;
        var whole = k.WholeVerse();
        var manual = map.Lookup(_name, to._name, k) ?? map.Lookup(_name, to._name, whole);
        if (manual is not null)
        {
            return manual.Select(t => t.Segment == 0 ? t.WithSegment(seg) : t).ToList();
        }
        var set = new SortedSet<VerseKey>();
        foreach (var o in ToOrg(whole))
        {
            foreach (var t in to.FromOrg(o))
            {
                set.Add(t);
            }
        }
        // An own segment from .vrs (ESG 10:3a) beats the carried one.
        return set.Select(t => t.Segment == 0 ? t.WithSegment(seg) : t).ToList();
    }

    /// <summary><c>BOOK c:v</c> or <c>BOOK c:v-w</c> → verses in order.</summary>
    internal static List<VerseKey>? Expand(string side)
    {
        side = side.Trim();
        var dash = side.IndexOf('-');
        if (dash < 0)
        {
            return VerseKey.TryParse(side, out var k) ? new List<VerseKey> { k } : null;
        }
        var start = side.Substring(0, dash);
        var endPart = side.Substring(dash + 1);
        if (!VerseKey.TryParse(start, out var s))
        {
            return null;
        }
        var numPart = new string(endPart.TakeWhile(char.IsAsciiDigit).ToArray());
        if (!ushort.TryParse(numPart, out var end) || s.Verse > end)
        {
            return null;
        }
        var outList = new List<VerseKey>();
        for (var verse = s.Verse; verse <= end; verse++)
        {
            outList.Add(new VerseKey(s.Book, s.Chapter, verse, s.Segment));
        }
        return outList;
    }
}
