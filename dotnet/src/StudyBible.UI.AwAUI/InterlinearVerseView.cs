// One verse of the interlinear drawn (Stage 3 M6): a DrawingSurface over the tier composer
// boxes. The node is built from AwAUI and this layer only — nothing here knows the app
// host — so a future virtualized screen places it as one item of the verse repeater.
// Words are painted with AwAUI.Text.TextLayout (which carries bidi and the combining marks
// of Hebrew niqqud) at the geometry the composer measured; a tap arrives in window
// coordinates and is converted to the content box before TierComposer.HitTest turns it
// into the word box that carries the Strong/lemma/morph of the word.
using System;
using System.Collections.Generic;
using AwAUI;
using AwAUI.Text;
using AwAUI.UI;
using StudyBible.App.Interlinear;

namespace StudyBible.UI.AwAUI;

/// <summary>Colours and type of the interlinear: ink for the translation, accent for the original, muted for the verse number.</summary>
public sealed record InterlinearStyle
{
    public Color Ink { get; init; } = Color.Black;

    public Color Accent { get; init; } = Color.Black;

    public Color Muted { get; init; } = Color.Black;

    public string TranslationFamily { get; init; } = "Literata";

    public string HebrewFamily { get; init; } = "Noto Serif Hebrew";

    public string GreekFamily { get; init; } = "Gentium Book Plus";

    /// <summary>Alpha of the selection rectangle behind a translation word or a verse number.</summary>
    public float HighlightAlpha { get; init; } = 0.22f;

    /// <summary>Alpha of the selection rectangle behind an original word (tier 1).</summary>
    public float AccentHighlightAlpha { get; init; } = 0.32f;

    /// <summary>Radius in logical pixels a tap may miss a word by.</summary>
    public float TapSlop { get; init; } = 6f;
}

/// <summary>
/// Painter of one laid out verse and the cache the screen keeps for it: one
/// <see cref="TextLayout"/> per word (shaping is the expensive part, the geometry is fixed
/// by the composer), one stable paint delegate and one paint version. A node rebuilt from
/// the same painter hands AwAUI the same delegate and the same version, so the surface is
/// not marked for repaint; changing the selection bumps the version instead.
/// </summary>
public sealed class InterlinearPainter
{
    private readonly InterlinearVerseLayout _verse;
    private readonly InterlinearStyle _style;
    private readonly InterlinearWordLayouts? _words;
    private readonly TextLayout?[] _layouts;
    private int? _selected;
    private IReadOnlyDictionary<int, Color>? _highlights;

    public InterlinearPainter(InterlinearVerseLayout verse, InterlinearStyle style,
        InterlinearWordLayouts? words = null)
    {
        ArgumentNullException.ThrowIfNull(verse);
        ArgumentNullException.ThrowIfNull(style);
        _verse = verse;
        _style = style;
        _words = words;
        _layouts = new TextLayout?[verse.Layout.Boxes.Count];
        TilePainter = Paint;
    }

    /// <summary>
    /// Paint delegate of the drawing surface: the same instance for the life of the painter,
    /// so <c>DrawingSurface.Diff</c> sees no change when the node is rebuilt from it.
    /// </summary>
    public Action<DrawingSurfacePaintContext, Rect> TilePainter { get; }

    /// <summary>Version of what the surface should show; grows when the selection changes.</summary>
    public int PaintVersion { get; private set; }

    /// <summary>
    /// Stored-highlight painting of the verse (OQ 36): box index → colour of the fragment
    /// that covers its pair, both rows of the pair painted whole. Compared by content, so a
    /// rebuild with the same painting does not bump the paint version.
    /// </summary>
    public IReadOnlyDictionary<int, Color>? Highlights
    {
        get => _highlights;
        set
        {
            if (!SameHighlights(_highlights, value))
            {
                _highlights = value;
                PaintVersion++;
            }
        }
    }

    private static bool SameHighlights(IReadOnlyDictionary<int, Color>? a, IReadOnlyDictionary<int, Color>? b)
    {
        if (a is null || a.Count == 0)
        {
            return b is null || b.Count == 0;
        }
        if (b is null || a.Count != b.Count)
        {
            return false;
        }
        foreach (var pair in a)
        {
            if (!b.TryGetValue(pair.Key, out var colour) || colour != pair.Value)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Index of the highlighted word box, null when nothing is selected.</summary>
    public int? Selected
    {
        get => _selected;
        set
        {
            if (_selected != value)
            {
                _selected = value;
                PaintVersion++;
            }
        }
    }

    /// <summary>
    /// Content box of the surface in its own coordinates, as AwAUI reports it through
    /// <c>OnContentBoxChanged</c>; the origin a tap is measured from.
    /// </summary>
    public Rect ContentBox { get; set; }

    public InterlinearVerseLayout Verse => _verse;

    /// <summary>
    /// Word box under a point of the surface content box: an exact hit first, then the
    /// nearest word within the tap slop; verse numbers are never hit.
    /// </summary>
    public WordBox? Hit(float x, float y)
    {
        int? index = TierComposer.HitTest(_verse.Layout, x, y, _style.TapSlop);
        return index is { } hit ? _verse.Layout.Boxes[hit] : null;
    }

    /// <summary>
    /// Word box under a tap. <paramref name="rootPosition"/> is the window position AwAUI
    /// delivers in <c>TapEvent.Position</c> (it is not translated by the dispatcher),
    /// <paramref name="surfaceBounds"/> is <c>Element.GetBoundingClientRect()</c> of the
    /// surface in the same window space, and <see cref="ContentBox"/> carries the padding
    /// inside the element.
    /// </summary>
    public WordBox? TapFromRoot(Point rootPosition, Rect surfaceBounds) =>
        Hit(rootPosition.X - surfaceBounds.X - ContentBox.X, rootPosition.Y - surfaceBounds.Y - ContentBox.Y);

    /// <summary>Paint the words intersecting <paramref name="tile"/> (same space as ContentBox).</summary>
    public void Paint(DrawingSurfacePaintContext context, Rect tile)
    {
        var dc = context.DrawingContext;
        var engine = context.TextEngine;
        var origin = context.ContentBox;
        var boxes = _verse.Layout.Boxes;
        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            var rect = new Rect(box.X, box.Y, box.Width, box.Height);
            if (!rect.Intersects(tile))
            {
                continue;
            }
            if (_highlights is not null && box.Tier != Tier.VerseNum
                && _highlights.TryGetValue(i, out var stored))
            {
                dc.FillRect(rect.Offset(origin.X, origin.Y), stored);
            }
            if (_selected == i)
            {
                dc.FillRect(rect.Offset(origin.X, origin.Y), HighlightOf(box));
            }
            var layout = _layouts[i];
            if (layout is null)
            {
                layout = _words is { } words
                    ? words.Get(engine, box, _style)
                    : InterlinearWordLayouts.Create(engine, box, _style);
                _layouts[i] = layout;
            }
            float x = _verse.RightToLeft ? rect.Right - layout.Width : rect.X;
            float y = rect.Y + (rect.Height - layout.Height) * 0.5f;
            layout.Paint(dc, new Point(origin.X + x, origin.Y + y));
        }
    }

    private Color HighlightOf(WordBox box) =>
        (box.Tier == Tier.Interlinear ? _style.Accent : _style.Ink)
            .WithAlpha(box.Tier == Tier.Interlinear ? _style.AccentHighlightAlpha : _style.HighlightAlpha);

}

/// <summary>
/// Painters of the verses of a chapter, one per verse: a screen keeps this alive across
/// rebuilds, so the surface it builds gets the same paint delegate and version back and
/// keeps the shaped words of a verse it already painted.
/// </summary>
public sealed class InterlinearPainters
{
    private readonly Dictionary<ushort, InterlinearPainter> _painters = new();
    private readonly Dictionary<ushort, InterlinearVerseLayout> _layouts = new();
    private readonly InterlinearWordLayouts _words;
    private InterlinearStyle? _style;

    /// <param name="words">
    /// Word layouts to share with the painters; null makes a cache of this chapter only. The
    /// reading screen hands its feed the one cache of the mounted screen, so it lives across a
    /// chapter switch too (the feed opens a new source for the next chapter).
    /// </param>
    public InterlinearPainters(InterlinearWordLayouts? words = null) =>
        _words = words ?? new InterlinearWordLayouts();

    /// <summary>
    /// Word layouts the painters share, keyed by content (see
    /// <see cref="InterlinearWordLayouts"/>): a word form painted in one verse is painted from
    /// the same laid out word in the next, and a retune — or a chapter switch, when the cache is
    /// the screen's — keeps them.
    /// </summary>
    public InterlinearWordLayouts Words => _words;

    /// <summary>Painter of a verse for this layout and style; a new layout of the same verse replaces it.</summary>
    public InterlinearPainter For(InterlinearVerseLayout verse, InterlinearStyle style)
    {
        ArgumentNullException.ThrowIfNull(verse);
        ArgumentNullException.ThrowIfNull(style);
        if (!Equals(style, _style))
        {
            _painters.Clear();
            _layouts.Clear();
            _style = style;
        }
        if (_painters.TryGetValue(verse.Verse, out var painter)
            && _layouts.TryGetValue(verse.Verse, out var laid)
            && ReferenceEquals(laid, verse))
        {
            return painter;
        }
        painter = new InterlinearPainter(verse, style, Words);
        _painters[verse.Verse] = painter;
        _layouts[verse.Verse] = verse;
        return painter;
    }

    /// <summary>Verses the cache holds a painter for.</summary>
    public int Count => _painters.Count;

    public void Clear()
    {
        _painters.Clear();
        _layouts.Clear();
    }
}

/// <summary>Builds the node of one interlinear verse for a virtualized verse repeater.</summary>
public static class InterlinearVerseView
{
    /// <summary>Tile edge of the drawing surface (AwAUI draws the surface in 256 px tiles).</summary>
    public const int TileSize = 256;

    /// <summary>Item height the repeater assumes until a verse has been measured once.</summary>
    public const double EstimatedItemHeight = 120;

    /// <summary>
    /// Node of one laid out verse over a painter the caller keeps (see
    /// <see cref="InterlinearPainters"/>): a clipped <see cref="DrawingSurface"/> of the
    /// exact size the composer laid the verse out for, painted in tiles. Rebuilding with the
    /// same painter and the same selection leaves the paint delegate and the paint version
    /// unchanged, so AwAUI does not repaint; a different selection bumps the version.
    /// <paramref name="onTap"/> receives the word box under the tap — its Strong, lemma and
    /// morphology are the card of a later stage.
    /// </summary>
    public static Node Build(
        InterlinearPainter painter,
        int? selected = null,
        Action<WordBox>? onTap = null)
    {
        ArgumentNullException.ThrowIfNull(painter);
        painter.Selected = selected;
        var surface = new DrawingSurface
        {
            ClipToBounds = true,
            TileSize = TileSize,
            Width = painter.Verse.Width,
            Height = painter.Verse.Height,
            PaintVersion = painter.PaintVersion,
            DrawTile = painter.TilePainter,
            OnContentBoxChanged = (contentBox, _) => painter.ContentBox = contentBox,
        };
        if (onTap is not null)
        {
            surface.OnTap = ev =>
            {
                if (ev.CurrentTarget is not { } target)
                {
                    return;
                }
                if (painter.TapFromRoot(ev.Position, target.GetBoundingClientRect()) is { } box)
                {
                    onTap(box);
                }
            };
        }
        return surface;
    }

    /// <summary>
    /// Node of one laid out verse with a painter made for this node alone. A screen that
    /// rebuilds its nodes should hold a painter per verse (<see cref="InterlinearPainters"/>)
    /// and call the painter overload: a fresh painter means a fresh paint delegate, which
    /// AwAUI reads as a changed surface and repaints.
    /// </summary>
    public static Node Build(
        InterlinearVerseLayout verse,
        InterlinearStyle style,
        int? selected = null,
        Action<WordBox>? onTap = null)
    {
        ArgumentNullException.ThrowIfNull(verse);
        ArgumentNullException.ThrowIfNull(style);
        return Build(new InterlinearPainter(verse, style), selected, onTap);
    }
}
