using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using AwAUI;
using AwAUI.UI;
using StudyBible.App;
using StudyBible.App.Interlinear;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Interlinear layer of the reading screen (Stage 3 M6 integration): the chrome switch, the
// feed of one chapter bound to the verse repeater, and the word card a tap on an original
// word opens. The switch mirrors ReaderSettings.Interlinear through ReaderSession (OQ 109),
// so the choice survives a restart; this type never writes a setting itself — the settings
// screen and the chrome switch of the reading screen both go through ReaderSession.
internal static class ReadingInterlinear
{
    /// <summary>Interlinear switch of the reading chrome; mirrors ReaderSettings.Interlinear (OQ 109).</summary>
    public static State<bool> Enabled { get; } = new(false);

    /// <summary>Font ids the tier composer asks the shared shaper for; 1:1 with <see cref="FontFiles"/>.</summary>
    public const uint TranslationFont = 0;
    public const uint HebrewFont = 1;
    public const uint GreekFont = 2;

    private const string FontResourcePrefix = "StudyBible.AppHost.Fonts.";

    private static readonly string[] FontFiles =
    {
        "Literata-Regular.ttf", "NotoSerifHebrew.ttf", "GentiumBookPlus-Regular.ttf",
    };

    private static bool _fontsRegistered;

    /// <summary>Layout knobs of one verse: the design sizes 17/13/11 x fontScale composed for the width.</summary>
    public static InterlinearLayoutOptions Options(double width, double fontScale) => new(
        (float)width,
        (float)(17 * fontScale),
        (float)(13 * fontScale),
        (float)(11 * fontScale),
        TranslationFont: TranslationFont,
        HebrewFont: HebrewFont,
        GreekFont: GreekFont);

    /// <summary>
    /// Colours and families of the interlinear from the reader palette: ink (--sb-text) for
    /// the translation, accent (--sb-accent) for the original, muted (--sb-muted) for the
    /// verse number, the embedded faces for the three scripts.
    /// </summary>
    public static InterlinearStyle Style()
    {
        bool dark = AppSettings.IsDark.Value;
        return new InterlinearStyle
        {
            Ink = Color.Parse(dark ? "#E8E6E0" : "#2B2520"),
            Accent = Color.Parse(dark ? "#E0705C" : "#9E2A20"),
            Muted = Color.Parse(dark ? "#9CA0A8" : "#7C6F5E"),
        };
    }

    /// <summary>
    /// Feed of one chapter over the originals module resolved for its book
    /// (<see cref="AppServices.InterlinearModuleIdFor"/>), with the verse text of the
    /// reading translation; null with an empty fault when there is no such module, and
    /// null with the message when opening the module failed.
    /// </summary>
    /// <param name="words">
    /// Word layout cache of the mounted screen: the screen's feed hands the same one to every
    /// chapter it opens, so a word form laid out in one chapter is not laid out again in the
    /// next. Null gives the source a cache of its own.
    /// </param>
    public static ReadingInterlinearSource? Open(AppServices services, string book, int chapter,
        Chapter? translation, InterlinearLayoutOptions options, InterlinearStyle style, out string fault,
        Action? onFault, InterlinearWordLayouts? words = null)
    {
        fault = string.Empty;
        if (services.InterlinearModuleIdFor(book) is null)
        {
            return null;
        }
        EnsureFonts(services.Shaper);
        try
        {
            var feed = services.OpenInterlinear(new ChapterRef(book, chapter), translation);
            return feed is null
                ? null
                : new ReadingInterlinearSource(feed, services.Shaper, options, style, onFault, words);
        }
        catch (Exception e) when (IsDataFault(e))
        {
            fault = e.Message;
            return null;
        }
    }

    /// <summary>
    /// Identity of the feed: the originals module, the book and chapter of the route and the
    /// reading translation. A change of any of them is a different feed.
    /// </summary>
    public static string FeedKey(string moduleId, string book, int chapter, string translation) =>
        moduleId + "/" + book + "/" + chapter.ToString(CultureInfo.InvariantCulture) + "/" + translation;

    /// <summary>
    /// Identity of the loaded <see cref="Chapter"/> a feed may be opened with: the reading
    /// translation module, the book and the chapter. A feed is never opened with a chapter of
    /// another key — that is what kept the translation line of the previous chapter.
    /// </summary>
    public static string ChapterDataKey(string moduleId, string book, int chapter) =>
        moduleId + "/" + book + "/" + chapter.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Item height the repeater assumes for a verse row until the row is measured once: 130 px
    /// for a 720 px line and 220 px for the 328 px line of a 360 px window, where the same
    /// verse wraps into more lines (the component's own guess of 120 px is the narrow guess).
    /// </summary>
    public static double EstimatedItemHeight(double width) => width >= 600 ? 130 : 220;

    /// <summary>
    /// Strong code as the card shows it: the modules store the bare number (Hebrew) or the
    /// prefixed code (ugnt "G1722"), so a bare number gets the H of a Hebrew word and the G
    /// of a Greek one.
    /// </summary>
    public static string StrongLabel(string strong, bool hebrew)
    {
        if (strong.Length == 0)
        {
            return string.Empty;
        }
        if (!char.IsAsciiDigit(strong[0]))
        {
            return strong;
        }
        return (hebrew ? "H" : "G") + strong;
    }

    /// <summary>
    /// Word card of a tap: the reference, the original word, Strong, lemma, morphology and
    /// gloss of the word, and the verse text of the reading translation. The close button is
    /// 44 px so the card is usable on a phone; a tap outside or on the same word closes it.
    /// </summary>
    public static Node WordCard(string reference, in WordBox box, InterlinearWord? word,
        string translation, double fontScale, Action close, Action? onStrong = null)
    {
        bool hebrew = word is not null ? word.Lang == AlignLang.Heb : box.Rtl;
        var card = new Div { Class = "sb-word-card" };
        card.Children.Add(new Div
        {
            Class = "sb-word-head",
            Children =
            {
                new Text(reference) { Class = "sb-word-ref" },
                new Div
                {
                    Class = "sb-word-close",
                    AriaLabel = Localization.Tr("Закрыть", "Close"),
                    Children = new NodeList { new Text("\u00d7") },
                    OnClick = _ => close(),
                },
            },
        });
        card.Children.Add(new Text(box.Text)
        {
            Class = hebrew ? "sb-word-original rtl" : "sb-word-original",
            Style = "font-size:" + Pixels(24 * fontScale) + ";",
        });
        string strong = StrongLabel(box.Strong, hebrew);
        if (strong.Length > 0)
        {
            // M4 part 2: the Strong row of the word card opens the dictionary card, like the
            // oracle's interlinear study screen does on a word tap (it reads the same markup).
            var strongField = Field(Localization.Tr("Strong", "Strong"), strong);
            if (onStrong is not null)
            {
                strongField = new Div
                {
                    Class = "sb-word-field sb-word-strong",
                    Children =
                    {
                        new Text(Localization.Tr("Strong", "Strong")) { Class = "sb-word-label" },
                        new Text(strong) { Class = "sb-word-value" },
                    },
                    AriaLabel = Localization.Tr("Открыть статью Стронга", "Open Strong’s entry"),
                    OnClick = ev =>
                    {
                        // Single channel: the card underneath must not also see the tap.
                        ev.StopPropagation();
                        onStrong();
                    },
                };
            }
            card.Children.Add(strongField);
        }
        string lemma = word?.Lemma ?? box.Lemma;
        if (lemma.Length > 0)
        {
            card.Children.Add(Field(Localization.Tr("Лемма", "Lemma"), lemma));
        }
        string morph = word?.Morph ?? box.Morph;
        if (morph.Length > 0)
        {
            card.Children.Add(Field(Localization.Tr("Морфология", "Morphology"), morph));
        }
        string gloss = word?.Gloss ?? string.Empty;
        if (gloss.Length > 0)
        {
            card.Children.Add(Field(Localization.Tr("Значение", "Gloss"), gloss));
        }
        if (translation.Length > 0)
        {
            card.Children.Add(new Div
            {
                Class = "sb-word-translation",
                Style = "font-size:" + Pixels(15 * fontScale) + ";line-height:1.4;",
                Children = new NodeList { new Text(translation) },
            });
        }
        return card;
    }

    private static Node Field(string label, string value) => new Div
    {
        Class = "sb-word-field",
        Children =
        {
            new Text(label) { Class = "sb-word-label" },
            new Text(value) { Class = "sb-word-value" },
        },
    };

    internal static bool IsDataFault(Exception e) => e is ModuleException or IOException or InvalidDataException
        or UnauthorizedAccessException or KeyNotFoundException or NotSupportedException or ObjectDisposedException;

    private static string Pixels(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture) + "px";

    // The tier composer shapes through the shared ITextShaper by font id; the app host hands
    // it the same embedded faces the AwAUI text engine registered at start, once per process.
    private static void EnsureFonts(ITextShaper shaper)
    {
        if (_fontsRegistered || shaper is not AwAuiTextShaper awaui)
        {
            return;
        }
        for (int i = 0; i < FontFiles.Length; i++)
        {
            if (TryLoadFont(FontFiles[i]) is { } bytes)
            {
                awaui.AddFont((uint)i, bytes);
            }
        }
        _fontsRegistered = true;
    }

    private static byte[]? TryLoadFont(string fileName)
    {
        using Stream? stream = typeof(ReadingInterlinear).Assembly
            .GetManifestResourceStream(FontResourcePrefix + fileName);
        if (stream is null)
        {
            return null;
        }
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}

// The interlinear feed of the mounted reading screen: one feed per originals module, book,
// chapter and translation, opened only when the Chapter of that same key is at hand (the
// chapter the verse feed was built from) and reopened when the chapter, the translation or
// the originals module changes. Layout knobs of the same chapter retune the feed instead of
// reading it again; a failed open is remembered per key, so a broken or missing module is
// not opened on every rebuild, and the screen shows the notice straight away.
internal sealed class ReadingInterlinearFeeds : IDisposable
{
    private ReadingInterlinearSource? _source;
    private string _key = string.Empty;
    private string _fault = string.Empty;

    /// <summary>
    /// Word layouts of the mounted screen, shared by every chapter its feed opens: the screen
    /// keeps one feed for its life and a chapter switch opens a new source, so the cache has to
    /// live here — inside a source it would start empty on the way into the next chapter.
    /// </summary>
    public InterlinearWordLayouts Words { get; } = new();

    /// <summary>Open feed of the current chapter, null while there is none.</summary>
    public ReadingInterlinearSource? Source => _source;

    /// <summary>Message of the failed open or read; empty while the feed is readable or unused.</summary>
    public string Fault => _source is { } source ? source.Fault ?? string.Empty : _fault;

    /// <summary>Number of times a feed was actually opened: a broken module is tried once per key.</summary>
    public int Opens { get; private set; }

    /// <summary>
    /// Bring the feed in step with the screen. <paramref name="moduleId"/> is the originals
    /// module resolved for <paramref name="book"/> (a rescan that changes the resolution is a
    /// different key, so the feed is reopened instead of reused), <paramref name="translation"/>
    /// the reading module of the route;
    /// <paramref name="chapterDataKey"/> is the key of the loaded
    /// <paramref name="chapterData"/>: a feed is opened only when that key is the one of this
    /// chapter and translation, so a verse of a chapter still loading never gets the
    /// translation line of the chapter before it.
    /// </summary>
    public ReadingInterlinearSource? Sync(AppServices services, string moduleId, string translation,
        string book, int chapter, Chapter? chapterData, string chapterDataKey, InterlinearLayoutOptions options,
        InterlinearStyle style, Action? onFault)
    {
        string expected = ReadingInterlinear.ChapterDataKey(translation, book, chapter);
        if (chapterData is null || !string.Equals(chapterDataKey, expected, StringComparison.Ordinal))
        {
            Close();
            return null;
        }
        string key = ReadingInterlinear.FeedKey(moduleId, book, chapter, translation);
        if (string.Equals(_key, key, StringComparison.Ordinal))
        {
            if (_source is null)
            {
                return null;
            }
            _source.Retune(options, style);
            return _source;
        }
        Close();
        _key = key;
        if (moduleId.Length == 0)
        {
            return null;
        }
        Opens++;
        _source = ReadingInterlinear.Open(services, book, chapter, chapterData, options, style,
            out string fault, onFault, Words);
        _fault = fault;
        return _source;
    }

    public void Close()
    {
        _source?.Dispose();
        _source = null;
        _key = string.Empty;
        _fault = string.Empty;
    }

    public void Dispose() => Close();
}

// One chapter of the interlinear as the verse feed draws it: the feed itself, the layout of
// the verses the repeater asked for, the painters that keep the shaped words of those verses
// across rebuilds, and the read failures that fall back to the plain verse text instead of
// taking the screen down.
internal sealed class ReadingInterlinearSource : IDisposable
{
    private readonly InterlinearFeed _feed;
    private readonly ITextShaper _shaper;
    private readonly Dictionary<ushort, InterlinearVerseLayout> _layouts = new();
    private readonly InterlinearPainters _painters;
    private readonly Action? _onFault;
    private InterlinearLayoutOptions _options;
    private InterlinearStyle _style;
    private int _generation;
    private bool _quiet;
    private bool _disposed;

    public ReadingInterlinearSource(InterlinearFeed feed, ITextShaper shaper,
        InterlinearLayoutOptions options, InterlinearStyle style, Action? onFault = null,
        InterlinearWordLayouts? words = null)
    {
        _feed = feed;
        _shaper = shaper;
        _options = options;
        _style = style;
        _onFault = onFault;
        _painters = new InterlinearPainters(words);
    }

    /// <summary>Message of the chapter read that failed; null while the feed is readable.</summary>
    public string? Fault { get; private set; }

    /// <summary>
    /// Word layout cache of the painters: the screen's cache when the feed was opened with one
    /// (see <see cref="ReadingInterlinearFeeds.Words"/>), so the next chapter starts warm.
    /// </summary>
    public InterlinearWordLayouts Words => _painters.Words;

    /// <summary>Verse listing reads the feed paid for: one for the life of an opened feed.</summary>
    public int VerseListReads => _feed.VerseListReads;

    /// <summary>Window reads of tokens and alignment the feed paid for (docs/OPEN-QUESTIONS.md 103).</summary>
    public int VerseReads => _feed.VerseReads;

    /// <summary>Grows when the layout is retuned (width, font scale or palette): rows re-realize.</summary>
    public int Generation => _generation;

    public string ModuleId => _feed.ModuleId;

    /// <summary>The options and style still describe this feed (a retune cleared everything else).</summary>
    public bool Matches(InterlinearLayoutOptions options, InterlinearStyle style) =>
        _options == options && _style == style;

    /// <summary>
    /// Take new layout knobs: the layouts and the shaped words of the old width are dropped,
    /// the feed (and its one chapter read) stays. Rows see the new generation and re-realize.
    /// </summary>
    public void Retune(InterlinearLayoutOptions options, InterlinearStyle style)
    {
        if (Matches(options, style))
        {
            return;
        }
        _options = options;
        _style = style;
        _layouts.Clear();
        _painters.Clear();
        _generation++;
    }

    /// <summary>
    /// Read the chapter and lay out its first verse: the one place a broken module or a
    /// missing face is turned into <see cref="Fault"/> before any row is built.
    /// </summary>
    public void Prepare()
    {
        if (_disposed)
        {
            return;
        }
        // the screen reads Fault right after Prepare, so this first read does not notify
        _quiet = true;
        try
        {
            var verses = _feed.Verses;
            if (!_feed.HasOriginals)
            {
                SetFault(Localization.Tr(
                    "в модуле " + _feed.ModuleId + " нет оригинального текста для этой главы — выберите другой модуль интерлинеара в настройках",
                    "module " + _feed.ModuleId + " has no original text for this chapter — pick another interlinear module in Settings"));
            }
            else if (verses.Count > 0 && Layout(verses[0]) is null && Fault is null)
            {
                SetFault(Localization.Tr("Стих не раскладывается", "The verse cannot be laid out"));
            }
        }
        catch (Exception e) when (ReadingInterlinear.IsDataFault(e))
        {
            SetFault(e.Message);
        }
        finally
        {
            _quiet = false;
        }
    }

    // A fault raised while the repeater realizes rows on a scroll has no rebuild of its own:
    // it bumps the generation (the rows re-realize as plain verse text) and tells the screen,
    // so the notice appears at once instead of on some later accidental rebuild.
    private void SetFault(string message)
    {
        if (Fault is not null)
        {
            return;
        }
        Fault = message;
        _generation++;
        if (!_quiet)
        {
            _onFault?.Invoke();
        }
    }

    /// <summary>
    /// Layout of one verse, laid out on the first ask of the row that shows it and cached
    /// afterwards; null when the verse is missing, the chapter failed to read, or the verse
    /// has nothing to lay out (the row then keeps its plain verse text).
    /// </summary>
    public InterlinearVerseLayout? Layout(ushort verse)
    {
        if (_disposed || Fault is not null)
        {
            return null;
        }
        if (_layouts.TryGetValue(verse, out var laid))
        {
            return laid;
        }
        try
        {
            if (_feed.Verse(verse) is not { } record)
            {
                return null;
            }
            var layout = InterlinearLayout.LayoutVerse(record, _shaper, _options);
            if (layout is null)
            {
                return null;
            }
            _layouts[verse] = layout;
            return layout;
        }
        catch (Exception e) when (ReadingInterlinear.IsDataFault(e))
        {
            SetFault(e.Message);
            return null;
        }
    }

    /// <summary>Painter of a laid out verse: one per verse, reused across rebuilds.</summary>
    public InterlinearPainter Painter(InterlinearVerseLayout layout) => _painters.For(layout, _style);

    /// <summary>
    /// Feed word behind a tapped box: the box carries the Strong, lemma, morphology and text
    /// of its first token, so the word is matched on the whole set — two occurrences of one
    /// Strong and lemma can differ in morphology (and in surface inside a cluster).
    /// </summary>
    public InterlinearWord? Word(ushort verse, in WordBox box)
    {
        if (_disposed)
        {
            return null;
        }
        try
        {
            if (_feed.Verse(verse) is not { } record)
            {
                return null;
            }
            InterlinearWord? sameText = null;
            foreach (var word in record.Words)
            {
                if (!string.Equals(word.Strong, box.Strong, StringComparison.Ordinal)
                    || !string.Equals(word.Lemma, box.Lemma, StringComparison.Ordinal)
                    || !string.Equals(word.Morph, box.Morph, StringComparison.Ordinal))
                {
                    continue;
                }
                if (word.Surface.Length > 0 && box.Text.Contains(word.Surface, StringComparison.Ordinal))
                {
                    return word;
                }
                sameText ??= word;
            }
            return sameText;
        }
        catch (Exception e) when (ReadingInterlinear.IsDataFault(e))
        {
            return null;
        }
    }

    /// <summary>Index of the box in its laid out verse: what the painter highlights.</summary>
    public static int IndexOf(InterlinearVerseLayout layout, in WordBox box)
    {
        var boxes = layout.Boxes;
        for (int i = 0; i < boxes.Count; i++)
        {
            var candidate = boxes[i];
            if (candidate.Tier == box.Tier && candidate.X == box.X && candidate.Y == box.Y
                && candidate.Width == box.Width
                && string.Equals(candidate.Text, box.Text, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>Verse text of the translation the feed was opened with, empty without one.</summary>
    public string Translation(ushort verse)
    {
        if (_disposed)
        {
            return string.Empty;
        }
        try
        {
            return _feed.Verse(verse)?.Translation ?? string.Empty;
        }
        catch (Exception e) when (ReadingInterlinear.IsDataFault(e))
        {
            return string.Empty;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _painters.Clear();
        _layouts.Clear();
        _feed.Dispose();
    }
}
