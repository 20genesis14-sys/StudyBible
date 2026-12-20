// Node and painter of one interlinear verse (Stage 3 M6): the surface the repeater will
// place, and what it actually paints — into a real AwAUI.DrawingContext with the real
// text engine, tiles culled, selection highlight, tap into the word box.
using System;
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

    private static int PaintWidth(InterlinearPainter painter, TextEngine engine, Rect tile)
    {
        var dc = new DrawingContext();
        var context = new DrawingSurfacePaintContext(dc, new Rect(0, 0, painter.Verse.Width, painter.Verse.Height),
            engine, null!, 1f);
        painter.Paint(context, tile);
        return dc.CommandByteLength;
    }

    [Fact]
    public void Build_returns_a_clipped_tiled_surface_of_the_verse_size()
    {
        var verse = Hebrew();
        var style = new InterlinearStyle();
        var surface = Assert.IsType<DrawingSurface>(
            InterlinearVerseView.Build(verse, style, selected: null, onTap: null));
        Assert.True(surface.ClipToBounds);
        Assert.Equal(256, surface.TileSize);
        Assert.Equal(InterlinearVerseView.TileSize, surface.TileSize);
        Assert.False(surface.AlwaysRepaint, "no forced repaint: the verse repaints on PaintVersion only");
        Assert.Equal(verse.Width, surface.Width);
        Assert.Equal(verse.Height, surface.Height);
        Assert.NotNull(surface.DrawTile);
        Assert.Null(surface.Draw);
        Assert.Null(surface.OnTap);
        Assert.Equal(0, surface.PaintVersion);

        var tapped = 0;
        var selected = Assert.IsType<DrawingSurface>(
            InterlinearVerseView.Build(verse, style, selected: 3, onTap: _ => tapped++));
        Assert.NotNull(selected.OnTap);
        Assert.NotEqual(0, selected.PaintVersion);
        Assert.Equal(surface.Height, selected.Height);
        _output.WriteLine("height=" + surface.Height + " width=" + surface.Width);
    }

    [Fact]
    public void Painting_a_tile_draws_only_the_words_inside_it()
    {
        var verse = Hebrew();
        var painter = new InterlinearPainter(verse, new InterlinearStyle());
        var engine = Engine();
        int full = PaintWidth(painter, engine, new Rect(0, 0, verse.Width, verse.Height));
        Assert.True(full > 0, "commands=" + full);

        var firstLine = verse.Boxes[0];
        float top = firstLine.Y;
        float bottom = firstLine.Y + firstLine.Height;
        int band = PaintWidth(painter, engine, new Rect(0, top, verse.Width, bottom - top));
        Assert.True(band > 0, "commands=" + band);
        Assert.True(band < full, "one line band " + band + " vs full " + full);

        int empty = PaintWidth(painter, engine, new Rect(0, -300f, verse.Width, 200f));
        Assert.Equal(0, empty);
        _output.WriteLine("bytes full=" + full + " firstLineBand=" + band + " emptyTile=" + empty);
    }

    [Fact]
    public void Selection_paints_a_highlight_behind_the_selected_word()
    {
        var verse = Hebrew();
        var engine = Engine();
        var plain = new InterlinearPainter(verse, new InterlinearStyle());
        int without = PaintWidth(plain, engine, new Rect(0, 0, verse.Width, verse.Height));

        int index = Enumerable.Range(0, verse.Boxes.Count).First(i => verse.Boxes[i].Tier == Tier.Interlinear);
        var marked = new InterlinearPainter(verse, new InterlinearStyle()) { Selected = index };
        int with = PaintWidth(marked, engine, new Rect(0, 0, verse.Width, verse.Height));
        Assert.True(with > without, "highlighted " + with + " vs plain " + without);
        _output.WriteLine("bytes plain=" + without + " selected=" + with);
    }

    [Fact]
    public void Both_scripts_paint_and_the_selected_word_is_the_one_that_was_hit()
    {
        var verse = Hebrew();
        var style = new InterlinearStyle();
        var painter = new InterlinearPainter(verse, style);
        var engine = Engine();
        Assert.True(PaintWidth(painter, engine, new Rect(0, 0, verse.Width, verse.Height)) > 0);

        var box = verse.Boxes.First(b => b.Tier == Tier.Interlinear);
        var hit = painter.Hit(box.X + box.Width * 0.5f, box.Y + box.Height * 0.5f);
        Assert.NotNull(hit);
        Assert.Equal(box.Strong, hit!.Value.Strong);
        Assert.Equal(box.Verse, hit.Value.Verse);
        Assert.True(verse.RightToLeft);
    }
}
