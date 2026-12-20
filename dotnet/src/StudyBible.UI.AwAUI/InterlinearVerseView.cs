// One verse of the interlinear drawn (Stage 3 M6): a DrawingSurface over the tier composer
// boxes. The node is built from AwAUI and this layer only — nothing here knows the app
// host — so a future virtualized screen places it as one item of the verse repeater.
// Words are painted with AwAUI.Text.TextLayout (which carries bidi and the combining marks
// of Hebrew niqqud) at the geometry the composer measured; tap goes through
// TierComposer.HitTest into the word box, which carries the Strong/lemma/morph of the word.
using System;
using System.Collections.Generic;
using AwAUI;
using AwAUI.Graphics.Text;
using AwAUI.Text;
using AwAUI.Text.Shaping;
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
/// Painter of one laid out verse: keeps one <see cref="TextLayout"/> per word (shaping is
/// the expensive part, the geometry is fixed by the composer) and paints only the words that
/// intersect the tile it is asked for.
/// </summary>
public sealed class InterlinearPainter
{
    private readonly InterlinearVerseLayout _verse;
    private readonly InterlinearStyle _style;
    private readonly TextLayout?[] _layouts;

    public InterlinearPainter(InterlinearVerseLayout verse, InterlinearStyle style, int? selected = null)
    {
        ArgumentNullException.ThrowIfNull(verse);
        ArgumentNullException.ThrowIfNull(style);
        _verse = verse;
        _style = style;
        _layouts = new TextLayout?[verse.Layout.Boxes.Count];
        Selected = selected;
    }

    /// <summary>Index of the highlighted word box, null when nothing is selected.</summary>
    public int? Selected { get; set; }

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
            if (Selected == i)
            {
                dc.FillRect(rect.Offset(origin.X, origin.Y), HighlightOf(box));
            }
            var layout = _layouts[i];
            if (layout is null)
            {
                layout = BuildLayout(engine, box, _style);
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

    private static TextLayout BuildLayout(TextEngine engine, WordBox box, InterlinearStyle style)
    {
        string family = box.Tier == Tier.Interlinear
            ? (box.Rtl ? style.HebrewFamily : style.GreekFamily)
            : style.TranslationFamily;
        var text = new TextStyle
        {
            FontFamilies = new[] { family },
            FontSize = box.Size,
            Color = box.Tier switch
            {
                Tier.Interlinear => style.Accent,
                Tier.VerseNum => style.Muted,
                _ => style.Ink,
            },
            FontWeight = box.Tier == Tier.VerseNum ? new FontWeight(600) : new FontWeight(400),
        };
        var paragraph = new ParagraphStyle
        {
            TextStyle = text,
            Direction = box.Rtl ? ParagraphDirection.RightToLeft : ParagraphDirection.LeftToRight,
            MaxLines = 1,
        };
        return engine.CreateLayout(UnicodeNormalization.ComposeNfc(box.Text), paragraph, float.PositiveInfinity);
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
    /// Node of one laid out verse: a clipped <see cref="DrawingSurface"/> of the exact size
    /// the composer laid the verse out for, painted in tiles and never repainted while the
    /// verse and the selection stay the same. <paramref name="onTap"/> receives the word box
    /// that was hit — its Strong, lemma and morphology are the card of a later stage.
    /// </summary>
    public static Node Build(
        InterlinearVerseLayout verse,
        InterlinearStyle style,
        int? selected = null,
        Action<WordBox>? onTap = null)
    {
        ArgumentNullException.ThrowIfNull(verse);
        ArgumentNullException.ThrowIfNull(style);
        var painter = new InterlinearPainter(verse, style, selected);
        var surface = new DrawingSurface
        {
            ClipToBounds = true,
            TileSize = TileSize,
            Width = verse.Width,
            Height = verse.Height,
            PaintVersion = selected is { } index ? index + 1 : 0,
            DrawTile = painter.Paint,
        };
        if (onTap is not null)
        {
            surface.OnTap = ev =>
            {
                if (painter.Hit(ev.Position.X, ev.Position.Y) is { } box)
                {
                    onTap(box);
                }
            };
        }
        return surface;
    }
}
