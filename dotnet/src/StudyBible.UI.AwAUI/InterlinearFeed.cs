// Interlinear feed of one chapter (Stage 3 M6): the tokenised original words of every
// verse (ModuleReader.ReadTokens / ReadAlignment) plus the verse text of the translation.
// The feed reads a verse listing first (ReadTokenVerses: verse numbers only) and then the
// tokens and alignment of a window of verses around the one a screen asks for, so a
// virtualized screen reads neither the rows nor the blobs of the verses it does not show
// (docs/OPEN-QUESTIONS.md 103). Verses are grouped on first access and cached.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using StudyBible.App.Interlinear;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// One word of the original text of a verse with its morphology. <see cref="AlignLang"/>
/// decides the font and the direction of the word (Hebrew is right-to-left, Greek LTR).
/// </summary>
public sealed record InterlinearWord(
    ushort Sequence,
    string Surface,
    string Lemma,
    string Strong,
    string Morph,
    string Gloss,
    AlignLang Lang);

/// <summary>
/// One verse of the interlinear feed: the original words in module order with their
/// token-to-span alignment rows, and the plain text of the translation of that verse
/// (empty when no translation chapter was handed to the feed).
/// </summary>
public sealed record InterlinearVerse(
    uint Chapter,
    ushort Verse,
    string Translation,
    IReadOnlyList<InterlinearWord> Words,
    IReadOnlyList<ModuleAlignEntry> Alignment)
{
    /// <summary>The verse reads right-to-left: at least one Hebrew original word.</summary>
    public bool RightToLeft
    {
        get
        {
            for (int i = 0; i < Words.Count; i++)
            {
                if (Words[i].Lang == AlignLang.Heb)
                {
                    return true;
                }
            }
            return false;
        }
    }
}

/// <summary>
/// Feed of one chapter of an interlinear (a module carrying tokens and alignment). The
/// verse listing is read on the first access of the chapter or any verse, the tokens and
/// alignment of a window of <see cref="VerseWindow"/> verses on the first access of a
/// verse inside it, and the verse itself is grouped once and cached; the feed owns nothing
/// but the cache — closing the module stays with whoever opened it, unless it was opened
/// by path through <see cref="Open(string,string,ushort,Chapter?,string?)"/>.
/// </summary>
public sealed class InterlinearFeed : IDisposable
{
    private readonly ModuleReader _module;
    private readonly ModuleReader? _ownedModule;
    private readonly Chapter? _translation;
    private readonly object _gate = new();
    /// <summary>
    /// Verses read per window: one token read and one alignment read cover this many verses.
    /// A screen shows about 15 verses (the reading measurements of M6), so one window is one
    /// screenful: the chapter is never read whole, and a 176 verse psalm scrolled end to end
    /// is eleven windows instead of one 1064 token read.
    /// </summary>
    internal const ushort VerseWindow = 16;

    private readonly Dictionary<ushort, InterlinearVerse> _verses = new();
    private readonly Dictionary<ushort, List<ModuleToken>> _tokensByVerse = new();
    private readonly Dictionary<ushort, List<ModuleAlignEntry>> _alignmentByVerse = new();
    private readonly HashSet<ushort> _readVerses = new();
    private ReadOnlyCollection<ushort> _verseOrder = Array.AsReadOnly(Array.Empty<ushort>());
    private HashSet<ushort> _tokenVerses = new();
    private Dictionary<ushort, string>? _translationByVerse;
    private bool _loaded;
    private int _verseListReads;
    private int _verseReads;
    private int _verseBuilds;
    private bool _disposed;

    private InterlinearFeed(
        ModuleReader module,
        ModuleReader? ownedModule,
        string bookCode,
        ushort chapter,
        Chapter? translation)
    {
        _module = module;
        _ownedModule = ownedModule;
        _translation = translation;
        BookCode = bookCode;
        ChapterNumber = chapter;
        ModuleId = module.Meta.Id;
    }

    /// <summary>Feed over a module reader the caller keeps alive.</summary>
    public static InterlinearFeed Open(ModuleReader module, string bookCode, ushort chapter, Chapter? translation = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        return new InterlinearFeed(module, null, bookCode, chapter, translation);
    }

    /// <summary>Feed that opens (and on dispose closes) the module file itself.</summary>
    public static InterlinearFeed Open(string modulePath, string bookCode, ushort chapter, Chapter? translation = null, string? cacheDirectory = null, long? cacheBudgetBytes = null)
    {
        var module = ModuleReader.Open(modulePath, cacheDirectory, cacheBudgetBytes);
        return new InterlinearFeed(module, module, bookCode, chapter, translation);
    }

    /// <summary>Module the originals are read from.</summary>
    public string ModuleId { get; }

    public string BookCode { get; }

    public ushort ChapterNumber { get; }

    /// <summary>Module direction is right-to-left (a Hebrew original).</summary>
    public bool RightToLeft => string.Equals(_module.Meta.Direction, "rtl", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The chapter carries at least one verse with original-language token rows in the module:
    /// false when the module does not cover this book or chapter, so the feed has no originals
    /// to draw (a translation-only row would look like the plain verse text and hide the gap).
    /// Triggers the one verse listing read and no token or alignment read.
    /// </summary>
    public bool HasOriginals
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                EnsureLoaded();
                return _tokenVerses.Count > 0;
            }
        }
    }

    /// <summary>
    /// Verses of the chapter with words or translation text, ascending. Triggers the one
    /// listing read (verse numbers only) and no token or alignment read.
    /// </summary>
    public IReadOnlyList<ushort> Verses
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                EnsureLoaded();
                return _verseOrder;
            }
        }
    }

    /// <summary>
    /// One verse of the feed, read with its window and grouped on first access and cached
    /// afterwards; null when the verse has neither words nor alignment rows nor translation
    /// text (no read is paid for a verse the chapter does not have).
    /// </summary>
    public InterlinearVerse? Verse(ushort verse)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_verses.TryGetValue(verse, out var cached))
            {
                return cached;
            }
            EnsureLoaded();
            if (!_tokenVerses.Contains(verse) && !_translationByVerse!.ContainsKey(verse))
            {
                return null;
            }
            EnsureVerseRead(verse);
            _tokensByVerse.TryGetValue(verse, out var tokens);
            var built = BuildVerse(verse, tokens);
            _verses[verse] = built;
            _verseBuilds++;
            return built;
        }
    }

    /// <summary>Verse listing reads executed so far (0 or 1 per feed, diagnostics).</summary>
    public int VerseListReads
    {
        get
        {
            lock (_gate)
            {
                return _verseListReads;
            }
        }
    }

    /// <summary>
    /// Window reads executed so far: each is one token read and one alignment read covering
    /// up to <see cref="VerseWindow"/> verses (diagnostics for tests and the report).
    /// </summary>
    public int VerseReads
    {
        get
        {
            lock (_gate)
            {
                return _verseReads;
            }
        }
    }

    /// <summary>Verses grouped so far (laziness diagnostics for tests and the report).</summary>
    public int VerseBuilds
    {
        get
        {
            lock (_gate)
            {
                return _verseBuilds;
            }
        }
    }

    /// <summary>
    /// Close an owned module handle. Runs under the read gate of the feed, so a read in
    /// flight on another thread finishes before the handle goes; every later read throws
    /// <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _ownedModule?.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(InterlinearFeed));
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }
        // the flag is set only after the listing is in place: a read that throws (a handle
        // closed elsewhere) leaves the feed untouched, so the next access fails the same way
        // instead of serving half a state
        var tokenVerses = _module.ReadTokenVerses(BookCode, ChapterNumber);
        var translationByVerse = new Dictionary<ushort, string>();
        if (_translation is not null)
        {
            foreach (var (number, text) in _translation.VerseTexts())
            {
                translationByVerse[number] = text;
            }
        }
        _tokenVerses = new HashSet<ushort>(tokenVerses);
        _translationByVerse = translationByVerse;
        _verseOrder = Order();
        _verseListReads++;
        _loaded = true;
    }

    /// <summary>
    /// Read the window of verses that holds <paramref name="verse"/>: one token read and one
    /// alignment read for up to <see cref="VerseWindow"/> verses, grouped per verse. A verse
    /// inside a window already read costs nothing; a verse read out of order shares the verses
    /// of its window that were read before it, so a row is never grouped twice; a read that
    /// throws leaves the verse unread, so the next access tries again instead of serving half
    /// a verse.
    /// </summary>
    private void EnsureVerseRead(ushort verse)
    {
        if (_readVerses.Contains(verse))
        {
            return;
        }
        ushort last = (ushort)Math.Min(verse + VerseWindow - 1, ushort.MaxValue);
        var tokens = _module.ReadTokens(BookCode, ChapterNumber, verse, last);
        var alignment = _module.ReadAlignment(BookCode, ChapterNumber, verse, last);
        foreach (var token in tokens)
        {
            if (_readVerses.Contains(token.Verse))
            {
                continue;
            }
            if (!_tokensByVerse.TryGetValue(token.Verse, out var list))
            {
                _tokensByVerse[token.Verse] = list = new List<ModuleToken>();
            }
            list.Add(token);
        }
        foreach (var entry in alignment)
        {
            if (_readVerses.Contains(entry.Verse))
            {
                continue;
            }
            if (!_alignmentByVerse.TryGetValue(entry.Verse, out var list))
            {
                _alignmentByVerse[entry.Verse] = list = new List<ModuleAlignEntry>();
            }
            list.Add(entry);
        }
        // every verse of the window is read now, rows or none: an alignment-only or
        // translation-only verse counts as read too, so it is never asked for twice
        for (int read = verse; read <= last; read++)
        {
            _readVerses.Add((ushort)read);
        }
        _verseReads++;
    }

    private ReadOnlyCollection<ushort> Order()
    {
        var numbers = new SortedSet<ushort>(_tokenVerses);
        foreach (var verse in _translationByVerse!.Keys)
        {
            numbers.Add(verse);
        }
        return new List<ushort>(numbers).AsReadOnly();
    }

    private static ReadOnlyCollection<T> View<T>(List<T> list) => new List<T>(list).AsReadOnly();

    private InterlinearVerse BuildVerse(ushort verse, List<ModuleToken>? tokens)
    {
        string translation = string.Empty;
        if (_translationByVerse!.TryGetValue(verse, out var text))
        {
            translation = text;
        }
        IReadOnlyList<ModuleAlignEntry> alignment = _alignmentByVerse.TryGetValue(verse, out var rows)
            ? View(rows)
            : Array.Empty<ModuleAlignEntry>();
        if (tokens is null || tokens.Count == 0)
        {
            return new InterlinearVerse(ChapterNumber, verse, translation,
                Array.Empty<InterlinearWord>(), alignment);
        }
        tokens.Sort(static (x, y) => x.Seq.CompareTo(y.Seq));
        var words = new List<InterlinearWord>(tokens.Count);
        foreach (var token in tokens)
        {
            words.Add(new InterlinearWord(token.Seq, token.Surface, token.Lemma,
                token.EffectiveStrong, token.Morph, token.Gloss, LangOf(token.Surface, _module.Meta.Direction)));
        }
        return new InterlinearVerse(ChapterNumber, verse, translation, words.AsReadOnly(), alignment);
    }

    /// <summary>Script of a token, read from the text itself: Hebrew block or Greek block.</summary>
    internal static AlignLang LangOf(string surface, string moduleDirection)
    {
        foreach (char c in surface)
        {
            if (c >= '\u0590' && c <= '\u05FF')
            {
                return AlignLang.Heb;
            }
            if ((c >= '\u0370' && c <= '\u03FF') || (c >= '\u1F00' && c <= '\u1FFF'))
            {
                return AlignLang.Grk;
            }
        }
        return string.Equals(moduleDirection, "rtl", StringComparison.OrdinalIgnoreCase)
            ? AlignLang.Heb
            : AlignLang.Other;
    }
}
