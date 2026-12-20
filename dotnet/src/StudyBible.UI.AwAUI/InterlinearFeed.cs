// Interlinear feed of one chapter (Stage 3 M6): the tokenised original words of every
// verse (ModuleReader.ReadTokens / ReadAlignment) plus the verse text of the translation.
// One token read and one alignment read per chapter; verses are grouped lazily on first
// access and cached, so a virtualized screen only materialises what it shows. The
// ModuleReader API stops at chapter granularity (no per-verse read), so laziness here
// means grouping and layout, not IO — see docs/OPEN-QUESTIONS.md 103.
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
/// chapter read happens on the first access of any verse, the verse grouping on the first
/// access of that verse; the feed owns nothing but the cache — closing the module stays
/// with whoever opened it, unless it was opened by path through
/// <see cref="Open(string,string,ushort,Chapter?,string?)"/>.
/// </summary>
public sealed class InterlinearFeed : IDisposable
{
    private readonly ModuleReader _module;
    private readonly ModuleReader? _ownedModule;
    private readonly Chapter? _translation;
    private readonly object _gate = new();
    private readonly Dictionary<ushort, InterlinearVerse> _verses = new();
    private ReadOnlyCollection<ushort> _verseOrder = Array.AsReadOnly(Array.Empty<ushort>());
    private Dictionary<ushort, List<ModuleToken>>? _tokensByVerse;
    private Dictionary<ushort, List<ModuleAlignEntry>>? _alignmentByVerse;
    private Dictionary<ushort, string>? _translationByVerse;
    private bool _loaded;
    private int _chapterReads;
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
    public static InterlinearFeed Open(string modulePath, string bookCode, ushort chapter, Chapter? translation = null, string? cacheDirectory = null)
    {
        var module = ModuleReader.Open(modulePath, cacheDirectory);
        return new InterlinearFeed(module, module, bookCode, chapter, translation);
    }

    /// <summary>Module the originals are read from.</summary>
    public string ModuleId { get; }

    public string BookCode { get; }

    public ushort ChapterNumber { get; }

    /// <summary>Module direction is right-to-left (a Hebrew original).</summary>
    public bool RightToLeft => string.Equals(_module.Meta.Direction, "rtl", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Verses of the chapter with words or translation text, ascending. Triggers the one
    /// chapter read of tokens and alignment.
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
    /// One verse of the feed, grouped and cached on first access; null when the verse has
    /// neither words nor translation text.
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
            if (!_tokensByVerse!.TryGetValue(verse, out var tokens) && !_translationByVerse!.ContainsKey(verse))
            {
                return null;
            }
            var built = BuildVerse(verse, tokens);
            _verses[verse] = built;
            _verseBuilds++;
            return built;
        }
    }

    /// <summary>Token+alignment chapter reads executed so far (one per feed, diagnostics).</summary>
    public int ChapterReads
    {
        get
        {
            lock (_gate)
            {
                return _chapterReads;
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
        // the flag is set only after the whole chapter has been grouped: a read that throws
        // (a broken pack surfacing as BadFormat, a handle closed elsewhere) leaves the feed
        // untouched, so the next access fails the same way instead of serving half a state
        var tokens = _module.ReadTokens(BookCode, ChapterNumber);
        var alignment = _module.ReadAlignment(BookCode, ChapterNumber);
        var tokensByVerse = new Dictionary<ushort, List<ModuleToken>>();
        var alignmentByVerse = new Dictionary<ushort, List<ModuleAlignEntry>>();
        foreach (var token in tokens)
        {
            if (!tokensByVerse.TryGetValue(token.Verse, out var list))
            {
                tokensByVerse[token.Verse] = list = new List<ModuleToken>();
            }
            list.Add(token);
        }
        foreach (var entry in alignment)
        {
            if (!alignmentByVerse.TryGetValue(entry.Verse, out var list))
            {
                alignmentByVerse[entry.Verse] = list = new List<ModuleAlignEntry>();
            }
            list.Add(entry);
        }
        var translationByVerse = new Dictionary<ushort, string>();
        if (_translation is not null)
        {
            foreach (var (number, text) in _translation.VerseTexts())
            {
                translationByVerse[number] = text;
            }
        }
        _tokensByVerse = tokensByVerse;
        _alignmentByVerse = alignmentByVerse;
        _translationByVerse = translationByVerse;
        _verseOrder = Order();
        _chapterReads++;
        _loaded = true;
    }

    private ReadOnlyCollection<ushort> Order()
    {
        var numbers = new SortedSet<ushort>(_tokensByVerse!.Keys);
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
        IReadOnlyList<ModuleAlignEntry> alignment = _alignmentByVerse!.TryGetValue(verse, out var rows)
            ? rows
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
                EffectiveStrong(token), token.Morph, token.Gloss, LangOf(token.Surface, _module.Meta.Direction)));
        }
        return new InterlinearVerse(ChapterNumber, verse, translation, words.AsReadOnly(),
            alignment is List<ModuleAlignEntry> mutable ? View(mutable) : alignment);
    }

    /// <summary>
    /// Strong code of a token. Modules store it either in the strong column (Greek, ugnt)
    /// or only as the Strong number inside the lemma column (Hebrew, oshb), and the Hebrew
    /// lemma carries a morphology prefix chain: "1980" and "d/1980" and "c/d/4428" are the
    /// same kind of Strong number behind the last slash. The prefix is dropped and the
    /// leading number kept; a lemma that ends in no number gives no Strong
    /// (docs/OPEN-QUESTIONS.md 101).
    /// </summary>
    internal static string EffectiveStrong(ModuleToken token)
    {
        if (token.Strong.Length > 0)
        {
            return token.Strong;
        }
        return StrongNumber(token.Lemma);
    }

    /// <summary>
    /// The Strong number at the end of a lemma: "1980" → "1980", "d/1980" → "1980", "1177+" →
    /// "1177", "c/6214+" → "6214". The trailing "+" is part of the Hebrew lemma notation (800
    /// oshb tokens carry it) and is not part of the number.
    /// </summary>
    internal static string StrongNumber(string lemma)
    {
        if (lemma.Length == 0)
        {
            return string.Empty;
        }
        int slash = lemma.LastIndexOf('/');
        string tail = slash >= 0 ? lemma.Substring(slash + 1) : lemma;
        if (tail.Length > 0 && tail[^1] == '+')
        {
            tail = tail.Substring(0, tail.Length - 1);
        }
        if (tail.Length == 0)
        {
            return string.Empty;
        }
        foreach (char c in tail)
        {
            if (!char.IsAsciiDigit(c))
            {
                return string.Empty;
            }
        }
        return tail;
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
