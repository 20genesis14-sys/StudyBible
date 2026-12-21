// Line-level glyph-run cache of the drawn interlinear (Stage 4 M8 perf step (a)): shaping the
// same word again costs a TextLayout — bidi analysis, item runs, glyph positions and the
// recorded paint data — even when the word-level shape cache answers the glyphs at once. A
// chapter repeats its word forms (Psalm 118 of oshb: 198 originals, 147 distinct forms; John 1
// of ugnt: 827 originals, 362 distinct), and a retune (window width, font scale) or a chapter
// switch lays the same words out again from scratch.
//
// So the cache is keyed by content — the word text, its face, size, colour, direction and
// weight — never by the verse or the painter: a word form that appears again anywhere in the
// chapter reuses one TextLayout, its one GlyphRun and its one paint data array. Two generations
// keep it bounded: a full scroll of a long chapter fills the current one and demotes the last,
// so what the screen shows is never evicted by what it scrolled past.
using System;
using System.Collections.Generic;
using AwAUI;
using AwAUI.Text;
using AwAUI.Text.Shaping;
using StudyBible.App.Interlinear;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Content-keyed cache of the laid out words the interlinear paints: one
/// <see cref="TextLayout"/> per (text, face, size, colour, direction, weight). A
/// <see cref="TextLayout"/> is immutable in geometry and caches the glyph run of its word on the
/// first paint, so sharing one across verses and painters records the same commands it recorded
/// alone — nothing of the drawn result changes.
/// </summary>
public sealed class InterlinearWordLayouts
{
    /// <summary>Entries one generation holds: the distinct words of a long chapter and then some.</summary>
    public const int GenerationCapacity = 2048;

    private Dictionary<Key, TextLayout> _current = new();
    private Dictionary<Key, TextLayout> _previous = new();
    private TextEngine? _engine;

    /// <summary>Words served from the cache: a layout neither shaped nor broken into lines again.</summary>
    public int Hits { get; private set; }

    /// <summary>Words that had to be laid out.</summary>
    public int Misses { get; private set; }

    /// <summary>Words the cache holds, both generations.</summary>
    public int Count => _current.Count + _previous.Count;

    /// <summary>
    /// Layout of one word box, from the cache when this content was laid out before. The engine
    /// owns the faces the layout references, so a cache of another engine is dropped on sight.
    /// </summary>
    public TextLayout Get(TextEngine engine, in WordBox box, InterlinearStyle style)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(style);
        if (!ReferenceEquals(_engine, engine))
        {
            Clear();
            _engine = engine;
        }
        var key = KeyOf(box, style);
        if (_current.TryGetValue(key, out var hit))
        {
            Hits++;
            return hit;
        }
        if (_previous.Remove(key, out hit))
        {
            Hits++;
            Admit(key, hit);
            return hit;
        }
        Misses++;
        var layout = Create(engine, box, style);
        Admit(key, layout);
        return layout;
    }

    /// <summary>Drop everything: the next ask lays the words out again.</summary>
    public void Clear()
    {
        _current.Clear();
        _previous.Clear();
    }

    /// <summary>
    /// Layout of one word box, not cached: the single place the face, the weight, the direction
    /// and the colour of a word box become an AwAUI <see cref="TextLayout"/>.
    /// </summary>
    public static TextLayout Create(TextEngine engine, in WordBox box, InterlinearStyle style)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(style);
        var text = new TextStyle
        {
            FontFamilies = new[] { FamilyOf(box, style) },
            FontSize = box.Size,
            Color = ColorOf(box, style),
            FontWeight = WeightOf(box),
        };
        var paragraph = new ParagraphStyle
        {
            TextStyle = text,
            Direction = box.Rtl ? ParagraphDirection.RightToLeft : ParagraphDirection.LeftToRight,
            MaxLines = 1,
        };
        return engine.CreateLayout(UnicodeNormalization.ComposeNfc(box.Text), paragraph, float.PositiveInfinity);
    }

    private void Admit(Key key, TextLayout layout)
    {
        if (_current.Count >= GenerationCapacity)
        {
            _previous.Clear();
            (_previous, _current) = (_current, _previous);
        }
        _current[key] = layout;
    }

    private static Key KeyOf(in WordBox box, InterlinearStyle style) =>
        new(box.Text, FamilyOf(box, style), box.Size, ColorOf(box, style), box.Rtl, WeightOf(box));

    private static string FamilyOf(in WordBox box, InterlinearStyle style) =>
        box.Tier == Tier.Interlinear
            ? (box.Rtl ? style.HebrewFamily : style.GreekFamily)
            : style.TranslationFamily;

    private static Color ColorOf(in WordBox box, InterlinearStyle style) =>
        box.Tier switch
        {
            Tier.Interlinear => style.Accent,
            Tier.VerseNum => style.Muted,
            _ => style.Ink,
        };

    private static int WeightOf(in WordBox box) => box.Tier == Tier.VerseNum ? 600 : 400;

    private readonly record struct Key(string Text, string Family, float Size, Color Color, bool Rtl, int Weight);
}
