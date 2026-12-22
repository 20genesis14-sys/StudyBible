// Node and painter of one interlinear verse (Stage 3 M6): the surface the repeater will
// place, what it actually paints into a real AwAUI.DrawingContext with the real text
// engine (tiles culled, selection highlight), the tap path from window coordinates into the
// word box, and the painter reuse that keeps a rebuilt verse from repainting.
using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using AwAUI.UI;
using StudyBible.App.Interlinear;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class InterlinearRenderTests
{
    private readonly ITestOutputHelper _output;

    public InterlinearRenderTests(ITestOutputHelper output) => _output = output;

    private static TextEngine Engine()
    {
        var fonts = new FontCollection();
        fonts.Register(TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        fonts.Register(TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        return new DefaultTextEngine(fonts, null, new[] { "Gentium Book Plus", "Noto Serif Hebrew" });
    }

    private static InterlinearVerseLayout Hebrew()
    {
        using var module = ModuleReader();
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var verse = feed.Verse(1)!;
        return InterlinearLayout.LayoutVerse(verse, InterlinearLayoutTests.Shaper(),
            InterlinearLayoutTests.Options())!;
    }

    private static StudyBible.Data.ModuleReader ModuleReader() =>
        StudyBible.Data.ModuleReader.Open(
            AwAuiTestData.Require(AwAuiTestData.ModuleFile("oshb.sb"), "module oshb.sb"));

    private static int PaintWidth(
        InterlinearVerseLayout verse, Action<DrawingSurfacePaintContext, Rect> draw, Rect tile)
    {
        var dc = new DrawingContext();
        var context = new DrawingSurfacePaintContext(dc, new Rect(0, 0, verse.Width, verse.Height),
            Engine(), null!, 1f);
        draw(context, tile);
        return dc.CommandByteLength;
    }

    [Fact]
    public void Build_returns_a_clipped_tiled_surface_of_the_verse_size()
    {
        var verse = Hebrew();
        var style = new InterlinearStyle();
        var painter = new InterlinearPainter(verse, style);
        var surface = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(painter));
        Assert.True(surface.ClipToBounds);
        Assert.Equal(256, surface.TileSize);
        Assert.Equal(InterlinearVerseView.TileSize, surface.TileSize);
        Assert.False(surface.AlwaysRepaint, "no forced repaint: the verse repaints on PaintVersion only");
        Assert.Equal(verse.Width, surface.Width);
        Assert.Equal(verse.Height, surface.Height);
        Assert.NotNull(surface.DrawTile);
        Assert.Null(surface.Draw);
        Assert.NotNull(surface.OnContentBoxChanged);
        Assert.Null(surface.OnTap);
        Assert.Equal(0, surface.PaintVersion);

        var selected = Assert.IsType<DrawingSurface>(
            InterlinearVerseView.Build(painter, selected: 3, onTap: _ => { }));
        Assert.NotNull(selected.OnTap);
        Assert.NotEqual(0, selected.PaintVersion);
        Assert.Equal(surface.Height, selected.Height);

        // the one-shot overload makes its own painter, so its paint delegate is a new one
        var oneShot = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(verse, style));
        Assert.NotSame(surface.DrawTile, oneShot.DrawTile);
        _output.WriteLine("height=" + surface.Height + " width=" + surface.Width);
    }

    [Fact]
    public void Painting_a_tile_draws_only_the_words_inside_it()
    {
        var verse = Hebrew();
        var painter = new InterlinearPainter(verse, new InterlinearStyle());
        int full = PaintWidth(verse, painter.TilePainter, new Rect(0, 0, verse.Width, verse.Height));
        Assert.True(full > 0, "commands=" + full);

        var firstLine = verse.Boxes[0];
        float top = firstLine.Y;
        float bottom = firstLine.Y + firstLine.Height;
        int band = PaintWidth(verse, painter.TilePainter, new Rect(0, top, verse.Width, bottom - top));
        Assert.True(band > 0, "commands=" + band);
        Assert.True(band < full, "one line band " + band + " vs full " + full);

        int empty = PaintWidth(verse, painter.TilePainter, new Rect(0, -300f, verse.Width, 200f));
        Assert.Equal(0, empty);
        _output.WriteLine("bytes full=" + full + " firstLineBand=" + band + " emptyTile=" + empty);
    }

    [Fact]
    public void Selection_paints_a_highlight_behind_the_selected_word()
    {
        var verse = Hebrew();
        var plain = new InterlinearPainter(verse, new InterlinearStyle());
        int without = PaintWidth(verse, plain.TilePainter, new Rect(0, 0, verse.Width, verse.Height));

        int index = Enumerable.Range(0, verse.Boxes.Count).First(i => verse.Boxes[i].Tier == Tier.Interlinear);
        var marked = new InterlinearPainter(verse, new InterlinearStyle()) { Selected = index };
        int with = PaintWidth(verse, marked.TilePainter, new Rect(0, 0, verse.Width, verse.Height));
        Assert.True(with > without, "highlighted " + with + " vs plain " + without);
        _output.WriteLine("bytes plain=" + without + " selected=" + with);
    }

    [Fact]
    public void Tap_arrives_in_window_coordinates_and_lands_on_the_word()
    {
        var verse = Hebrew();
        var painter = new InterlinearPainter(verse, new InterlinearStyle());
        var box = verse.Boxes.First(b => b.Tier == Tier.Interlinear && b.Strong.Length > 0);

        // the surface sits inside the window (scrolled feed, padding, header) and has its
        // own padding: TapEvent.Position is the window point, the boxes live in the content box
        var bounds = new Rect(16f, 480f, verse.Width, verse.Height);
        var content = new Rect(60f, 30f, verse.Width - 120f, verse.Height - 60f);
        painter.ContentBox = content;

        var windowPoint = new Point(
            bounds.X + content.X + box.X + box.Width * 0.5f,
            bounds.Y + content.Y + box.Y + box.Height * 0.5f);
        var hit = painter.TapFromRoot(windowPoint, bounds);
        Assert.NotNull(hit);
        Assert.Equal(box.Strong, hit!.Value.Strong);
        Assert.Equal(box.Verse, hit.Value.Verse);
        Assert.Equal(box.Text, hit.Value.Text);

        // the padding is part of the conversion: the same point read from the border box lands
        // off the word and misses
        var unpadded = new Point(
            bounds.X + box.X + box.Width * 0.5f,
            bounds.Y + box.Y + box.Height * 0.5f);
        Assert.Null(painter.TapFromRoot(unpadded, bounds));

        // the window origin is subtracted too: a point that is already content-local lands
        // 480 px above the verse and misses
        var local = new Point(box.X + box.Width * 0.5f, box.Y + box.Height * 0.5f);
        Assert.Null(painter.TapFromRoot(local, bounds));

        // the same local point is the one the painter itself hits
        var direct = painter.Hit(local.X, local.Y);
        Assert.NotNull(direct);
        Assert.Equal(box.Strong, direct!.Value.Strong);
    }

    [Fact]
    public void Rebuilding_the_node_from_the_same_painter_keeps_the_delegate_and_version()
    {
        var style = new InterlinearStyle();
        var verse = Hebrew();
        var painters = new InterlinearPainters();
        var painter = painters.For(verse, style);
        Assert.Equal(1, painters.Count);
        Assert.Same(painter, painters.For(verse, style));

        var first = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(painter));
        var second = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(painter));
        Assert.Same(first.DrawTile, second.DrawTile);
        Assert.Equal(first.PaintVersion, second.PaintVersion);
        Assert.Equal(0, first.PaintVersion);

        // a new selection bumps the version on the same delegate: AwAUI repaints, and only then
        var selected = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(painter, selected: 2));
        Assert.Same(first.DrawTile, selected.DrawTile);
        Assert.Equal(1, selected.PaintVersion);
        var back = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(painter, selected: null));
        Assert.Same(first.DrawTile, back.DrawTile);
        Assert.Equal(2, back.PaintVersion);

        // the painted words stay cached across the rebuilds: painting through the node keeps
        // the same command bytes and adds no shaping work
        int once = PaintWidth(verse, first.DrawTile!, new Rect(0, 0, verse.Width, verse.Height));
        int twice = PaintWidth(verse, second.DrawTile!, new Rect(0, 0, verse.Width, verse.Height));
        Assert.Equal(once, twice);

        // a verse laid out again is a different layout: the cache replaces its painter
        using var module = ModuleReader();
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var relaid = InterlinearLayout.LayoutVerse(feed.Verse(1)!, InterlinearLayoutTests.Shaper(),
            InterlinearLayoutTests.Options())!;
        Assert.NotSame(painter, painters.For(relaid, style));
        Assert.Equal(1, painters.Count);
    }

    [Fact]
    public void Highlights_compare_by_content_so_the_same_painting_never_repaints()
    {
        var verse = Hebrew();
        var painter = new InterlinearPainter(verse, new InterlinearStyle());
        var yellow = Color.Parse("#FFC34D");
        var green = Color.Parse("#66B96B");
        int version = painter.PaintVersion;

        // the first non-empty painting is a change
        painter.Highlights = new Dictionary<int, Color> { [0] = yellow, [1] = green };
        Assert.Equal(version + 1, painter.PaintVersion);

        // the same content in a fresh dictionary is the same painting: no repaint
        painter.Highlights = new Dictionary<int, Color> { [0] = yellow, [1] = green };
        Assert.Equal(version + 1, painter.PaintVersion);

        // a changed colour repaints, a grown painting repaints
        painter.Highlights = new Dictionary<int, Color> { [0] = green, [1] = green };
        Assert.Equal(version + 2, painter.PaintVersion);
        painter.Highlights = new Dictionary<int, Color> { [0] = green, [1] = green, [2] = yellow };
        Assert.Equal(version + 3, painter.PaintVersion);

        // empty and null are the same painting — the nothing-to-paint state
        painter.Highlights = new Dictionary<int, Color>();
        Assert.Equal(version + 4, painter.PaintVersion);
        painter.Highlights = null;
        Assert.Equal(version + 4, painter.PaintVersion);
        painter.Highlights = new Dictionary<int, Color>();
        Assert.Equal(version + 4, painter.PaintVersion);

        // a shrunk painting repaints again
        painter.Highlights = new Dictionary<int, Color> { [2] = yellow };
        Assert.Equal(version + 5, painter.PaintVersion);
    }

    [Fact]
    public void Both_scripts_paint_and_the_hit_is_the_word_that_was_asked_for()
    {
        var verse = Hebrew();
        var painter = new InterlinearPainter(verse, new InterlinearStyle());
        Assert.True(PaintWidth(verse, painter.TilePainter, new Rect(0, 0, verse.Width, verse.Height)) > 0);

        var box = verse.Boxes.First(b => b.Tier == Tier.Interlinear);
        var hit = painter.Hit(box.X + box.Width * 0.5f, box.Y + box.Height * 0.5f);
        Assert.NotNull(hit);
        Assert.Equal(box.Strong, hit!.Value.Strong);
        Assert.Equal(box.Verse, hit.Value.Verse);
        Assert.True(verse.RightToLeft);
    }
}
