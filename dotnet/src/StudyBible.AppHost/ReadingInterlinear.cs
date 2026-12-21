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
// word opens. The switch is a process cell of its own and is not persisted: ReaderSettings
// belongs to the settings milestone (docs/OPEN-QUESTIONS.md 106), and the original module
// pick stays AppServices.InterlinearModuleId (OQ 102). No type here writes a setting.
internal static class ReadingInterlinear
{
    /// <summary>Interlinear switch of the reading chrome; process state, not a reader setting (OQ 106).</summary>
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
    /// Feed of one chapter over the module <see cref="AppServices.InterlinearModuleId"/>
    /// names, with the verse text of the reading translation; null with an empty fault when
    /// there is no such module, and null with the message when opening the module failed.
    /// </summary>
    public static ReadingInterlinearSource? Open(string book, int chapter, Chapter? translation,
        InterlinearLayoutOptions options, InterlinearStyle style, out string fault)
    {
        fault = string.Empty;
        if (ReaderSession.Failure is not null)
        {
            return null;
        }
        var services = ReaderSession.Services;
        if (services.InterlinearModuleId is null)
        {
            return null;
        }
        EnsureFonts(services.Shaper);
        try
        {
            var feed = services.OpenInterlinear(new ChapterRef(book, chapter), translation);
            return feed is null
                ? null
                : new ReadingInterlinearSource(feed, services.Shaper, options, style);
        }
        catch (Exception e) when (IsDataFault(e))
        {
            fault = e.Message;
            return null;
        }
    }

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
        string translation, double fontScale, Action close)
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
            card.Children.Add(Field(Localization.Tr("Strong", "Strong"), strong));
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

// One chapter of the interlinear as the verse feed draws it: the feed itself, the layout of
// the verses the repeater asked for, the painters that keep the shaped words of those verses
// across rebuilds, and the read failures that fall back to the plain verse text instead of
// taking the screen down.
internal sealed class ReadingInterlinearSource : IDisposable
{
    private readonly InterlinearFeed _feed;
    private readonly ITextShaper _shaper;
    private readonly Dictionary<ushort, InterlinearVerseLayout> _layouts = new();
    private readonly InterlinearPainters _painters = new();
    private InterlinearLayoutOptions _options;
    private InterlinearStyle _style;
    private int _generation;
    private bool _disposed;

    public ReadingInterlinearSource(InterlinearFeed feed, ITextShaper shaper,
        InterlinearLayoutOptions options, InterlinearStyle style)
    {
        _feed = feed;
        _shaper = shaper;
        _options = options;
        _style = style;
    }

    /// <summary>Message of the chapter read that failed; null while the feed is readable.</summary>
    public string? Fault { get; private set; }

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
        try
        {
            var verses = _feed.Verses;
            if (verses.Count > 0 && Layout(verses[0]) is null && Fault is null)
            {
                Fault = Localization.Tr("Стих не раскладывается", "The verse cannot be laid out");
            }
        }
        catch (Exception e) when (ReadingInterlinear.IsDataFault(e))
        {
            Fault = e.Message;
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
            Fault = e.Message;
            return null;
        }
    }

    /// <summary>Painter of a laid out verse: one per verse, reused across rebuilds.</summary>
    public InterlinearPainter Painter(InterlinearVerseLayout layout) => _painters.For(layout, _style);

    /// <summary>
    /// Feed word behind a tapped box: the box carries the Strong, lemma and morphology of its
    /// first token, so the word is matched on those (and on its surface when a cluster shares them).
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
            InterlinearWord? loose = null;
            foreach (var word in record.Words)
            {
                if (!string.Equals(word.Strong, box.Strong, StringComparison.Ordinal)
                    || !string.Equals(word.Lemma, box.Lemma, StringComparison.Ordinal))
                {
                    continue;
                }
                if (word.Surface.Length > 0 && box.Text.Contains(word.Surface, StringComparison.Ordinal))
                {
                    return word;
                }
                loose ??= word;
            }
            return loose;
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
