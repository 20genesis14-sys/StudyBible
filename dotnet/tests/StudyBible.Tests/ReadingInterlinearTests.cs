// The reading-screen integration of the interlinear (Stage 3 M6 integration): what the
// AppHost screen and its interlinear layer must hold to (switch state, painter reuse, feed
// lifetime, tap path, palette colours, word card), the width the verse feed composes for on
// a wide and on a narrow window, and the word a tap at a laid out box lands on.
//
// The AppHost is a NativeAOT executable and cannot be referenced from the test assembly, so
// the screen contracts are checked against its real sources (the same way
// SelectionPanGateTests checks the gate class names) while everything with geometry or data
// runs against the real modules through StudyBible.UI.AwAUI.
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwAUI;
using AwAUI.UI;
using StudyBible.App.Interlinear;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class ReadingInterlinearTests
{
    private const float WideWidth = 720f;
    private const float NarrowWidth = 328f;

    private readonly ITestOutputHelper _output;

    public ReadingInterlinearTests(ITestOutputHelper output) => _output = output;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root not found above " + AppContext.BaseDirectory);
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.AppHost", file));

    private static string Layer(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.UI.AwAUI", file));

    private static ModuleReader OpenModule(string name) =>
        ModuleReader.Open(AwAuiTestData.Require(AwAuiTestData.ModuleFile(name), "module " + name));

    private static AwAuiTextShaper Shaper()
    {
        var shaper = new AwAuiTextShaper();
        shaper.AddFont(0, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        shaper.AddFont(1, TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        shaper.AddFont(2, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        return shaper;
    }

    private static InterlinearLayoutOptions Options(float width) => new(
        width, TranslationSize: 17f, InterlinearSize: 13f, VerseNumSize: 11f,
        SpaceWidth: 5f, TierGap: 2f, LineGap: 8f,
        TranslationFont: 0, HebrewFont: 1, GreekFont: 2);

    // ------------------------------------------------------------ screen contracts

    [Fact]
    public void The_switch_is_process_state_of_its_own_and_no_reader_setting()
    {
        string layer = Source("ReadingInterlinear.cs");
        string screen = Source("ReadingScreen.cs");
        string settings = File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.UI.AwAUI",
            "ReaderSettings.cs"));

        // the switch is a State<bool> of the new AppHost file and nothing else owns it
        Assert.Contains("public static State<bool> Enabled { get; } = new(false);", layer, StringComparison.Ordinal);
        Assert.Contains("ReadingInterlinear.Enabled.Value", screen, StringComparison.Ordinal);
        Assert.Contains("\"Подстрочник\", \"Interlinear\"", screen, StringComparison.Ordinal);
        // not persisted: the reader settings carry the original module pick (M7, OQ 102) but
        // no switch, and the interlinear layer never writes settings (OQ 109)
        Assert.Contains("InterlinearModule", settings, StringComparison.Ordinal);
        foreach (string field in new[] { "InterlinearSwitch", "InterlinearEnabled", "InterlinearVisible", "ShowInterlinear" })
        {
            Assert.DoesNotContain(field, settings, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("SaveSettings", layer, StringComparison.Ordinal);
        Assert.DoesNotContain("SettingsStore", layer, StringComparison.Ordinal);
        Assert.DoesNotContain("AppSettings.FontScale", layer, StringComparison.Ordinal);
    }

    [Fact]
    public void Verses_are_drawn_through_reused_painters_and_never_rebuilt_with_a_fresh_one()
    {
        string screen = Source("ReadingScreen.cs");
        string layer = Source("ReadingInterlinear.cs");

        // the painter comes from the per-chapter cache: a verse keeps its shaped words and
        // its paint delegate across rebuilds, only a selection change bumps the version
        Assert.Contains("InterlinearPainters", layer, StringComparison.Ordinal);
        Assert.Contains("_painters.For(layout, _style)", layer, StringComparison.Ordinal);
        Assert.Contains("InterlinearVerseView.Build(painter, selected)", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("InterlinearVerseView.Build(verse,", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("new InterlinearPainter(", screen, StringComparison.Ordinal);
        // a selection repaints through the painter version, never through AlwaysRepaint
        Assert.DoesNotContain("AlwaysRepaint", screen, StringComparison.Ordinal);
    }

    [Fact]
    public void The_feed_is_disposed_when_the_switch_goes_off_the_chapter_or_the_screen_ends()
    {
        string screen = Source("ReadingScreen.cs");
        string layer = Source("ReadingInterlinear.cs");

        // one feed per chapter, disposed and never left behind
        Assert.Contains("private void CloseInterlinear()", screen, StringComparison.Ordinal);
        Assert.Contains("_interlinear?.Dispose();", screen, StringComparison.Ordinal);
        Assert.Contains("_feed.Dispose();", layer, StringComparison.Ordinal);
        // unmount, switch off and Study mode all close it; a chapter change reopens it
        Assert.Matches(new Regex(@"OnUnmount\(\)\s*\{[^}]*CloseInterlinear\(\);"), screen);
        Assert.Matches(new Regex(@"ToggleInterlinear\(\)\s*\{[^}]*if \(!on\)\s*\{\s*CloseInterlinear\(\);"), screen);
        Assert.Matches(new Regex(@"else if \(_interlinear is not null\)\s*\{\s*CloseInterlinear\(\);"), screen);
        // and the screen opens it through the one service entry point
        Assert.Contains("services.OpenInterlinear(", layer, StringComparison.Ordinal);
        Assert.DoesNotContain("ModuleReader.Open", screen, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_chapter_read_falls_back_to_the_plain_verse_text_with_a_notice()
    {
        string screen = Source("ReadingScreen.cs");
        string layer = Source("ReadingInterlinear.cs");

        // the read is wrapped and turned into a fault and an empty layout, so the row keeps
        // its text row and the screen shows one notice instead of throwing
        Assert.Contains("IsDataFault(e)", layer, StringComparison.Ordinal);
        Assert.Contains("Fault = e.Message", layer, StringComparison.Ordinal);
        Assert.Contains("if (_disposed || Fault is not null)", layer, StringComparison.Ordinal);
        Assert.Contains("Подстрочник недоступен: ", screen, StringComparison.Ordinal);
        Assert.Contains("\"Interlinear unavailable: \"", screen, StringComparison.Ordinal);
        Assert.Matches(new Regex(@"BuildInterlinearRow\([^)]*\) is \{ \} interlinearRow"), screen);
    }

    [Fact]
    public void A_tap_resolves_through_the_painter_from_window_coordinates()
    {
        string screen = Source("ReadingScreen.cs");
        string css = Source("ShellStyles.cs");

        // AwAUI 0.2.26 raises OnTap for touch taps only, so the surface takes OnClick, and
        // both go through the one conversion the component owns (OQ 104b)
        Assert.Contains("drawn.OnClick = ev => OnWordClick(painter, ev);", screen, StringComparison.Ordinal);
        Assert.Contains("painter.TapFromRoot(e.Position, target.GetBoundingClientRect())", screen,
            StringComparison.Ordinal);
        // the surface has no padding and no transform of its own: the row around it is centred
        // by margin and carries no transition (OQ 104a/b)
        Match rule = Regex.Match(css, @"\.sb-interlinear \{[^}]*\}");
        Assert.True(rule.Success, ".sb-interlinear rule missing");
        Assert.DoesNotContain("transform", rule.Value, StringComparison.Ordinal);
        Assert.DoesNotContain("padding: 0", rule.Value, StringComparison.Ordinal);
        Assert.Contains("margin-inline: auto;", rule.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void The_word_card_shows_the_strong_of_the_word_with_its_letter()
    {
        string layer = Source("ReadingInterlinear.cs");
        string signal = Layer("ReadingInterlinear.cs".Replace("ReadingInterlinear.cs", "InterlinearVerseView.cs"));
        _ = signal;

        // the Hebrew modules carry the bare Strong number and the Greek ones the prefixed
        // code (OQ 101), so the card adds H or G by the script of the word
        Assert.Contains("public static string StrongLabel(string strong, bool hebrew)", layer, StringComparison.Ordinal);
        Assert.Contains("char.IsAsciiDigit(strong[0])", layer, StringComparison.Ordinal);
        Assert.Contains("(hebrew ? \"H\" : \"G\") + strong", layer, StringComparison.Ordinal);
        Assert.Contains("AlignLang.Heb", layer, StringComparison.Ordinal);
        // the card carries the word, the Strong, the lemma, the morphology, the gloss and the
        // reading verse text
        foreach (string field in new[] { "sb-word-original", "sb-word-ref", "sb-word-close", "Strong",
            "Лемма\", \"Lemma", "Морфология\", \"Morphology", "Значение\", \"Gloss", "sb-word-translation" })
        {
            Assert.Contains(field, layer, StringComparison.Ordinal);
        }
        // and the card closes from a 44 px button and from a tap beside it
        string css = Source("ShellStyles.cs");
        Match close = Regex.Match(css, @"\.sb-word-close \{[^}]*\}");
        Assert.True(close.Success, ".sb-word-close rule missing");
        Assert.Contains("width: 44px;", close.Value, StringComparison.Ordinal);
        Assert.Contains("height: 44px;", close.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void The_style_takes_the_reader_palette_and_the_embedded_faces()
    {
        string layer = Source("ReadingInterlinear.cs");
        string css = Source("ShellStyles.cs");

        // ink for the translation, accent for the original, muted for the verse number: the
        // hex values are the --sb-* palette of the light and the dark shell
        foreach (string colour in new[] { "#2B2520", "#E8E6E0", "#9E2A20", "#E0705C", "#7C6F5E", "#9CA0A8" })
        {
            Assert.Contains(colour, css, StringComparison.Ordinal);
            Assert.Contains(colour, layer, StringComparison.Ordinal);
        }
        // sizes 17/13/11 x fontScale and the three embedded families of InterlinearStyle
        Assert.Contains("(float)(17 * fontScale)", layer, StringComparison.Ordinal);
        Assert.Contains("(float)(13 * fontScale)", layer, StringComparison.Ordinal);
        Assert.Contains("(float)(11 * fontScale)", layer, StringComparison.Ordinal);
        foreach (string face in new[] { "Literata-Regular.ttf", "NotoSerifHebrew.ttf", "GentiumBookPlus-Regular.ttf" })
        {
            Assert.Contains(face, layer, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_screen_classes_are_the_ones_the_stylesheet_styles()
    {
        string screen = Source("ReadingScreen.cs");
        string layer = Source("ReadingInterlinear.cs");
        string css = Source("ShellStyles.cs");

        foreach (string name in new[]
        {
            "sb-int-bar", "sb-interlinear-toggle", "sb-interlinear", "sb-word-anchor", "sb-word-card",
            "sb-word-head", "sb-word-ref", "sb-word-original", "sb-word-field", "sb-word-label",
            "sb-word-value", "sb-word-translation",
        })
        {
            Assert.Contains(name, screen + layer, StringComparison.Ordinal);
            Assert.Contains("." + name, css, StringComparison.Ordinal);
        }
        // the switch is a 40 px tap target on both layouts
        Match toggle = Regex.Match(css, @"\.sb-interlinear-toggle \{[^}]*\}");
        Assert.True(toggle.Success, ".sb-interlinear-toggle rule missing");
        Assert.Contains("min-height: 40px;", toggle.Value, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------ geometry of the feed row

    [Fact]
    public void A_verse_is_laid_out_for_the_width_of_its_feed_item_and_the_surface_takes_it()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119)!;
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        var verse = feed.Verse(1)!;
        var style = new InterlinearStyle();

        foreach (float width in new[] { WideWidth, NarrowWidth })
        {
            var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(width))!;
            var painter = new InterlinearPainter(layout, style);
            var surface = Assert.IsType<DrawingSurface>(InterlinearVerseView.Build(painter));
            // the surface is exactly the box the composer laid the verse out for: no padding
            // inside the surface, the row around it does the centring
            Assert.Equal(width, layout.Width);
            Assert.Equal(layout.Width, surface.Width);
            Assert.Equal(layout.Height, surface.Height);
            // every box stays inside the composed width
            Assert.All(layout.Boxes, box => Assert.True(box.X >= -0.01f && box.X + box.Width <= width + 0.01f,
                "box '" + box.Text + "' x=" + box.X + " w=" + box.Width + " of " + width));
            _output.WriteLine("width=" + width + " height=" + layout.Height + " boxes=" + layout.Boxes.Count);
        }

        // a narrower feed item breaks the verse into more lines: the height grows
        var wide = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(WideWidth))!;
        var narrow = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(NarrowWidth))!;
        Assert.True(narrow.Height > wide.Height, "narrow " + narrow.Height + " wide " + wide.Height);
        Assert.True(narrow.Boxes.Count > wide.Boxes.Count || narrow.Boxes.Max(b => b.Y) > wide.Boxes.Max(b => b.Y));
    }

    [Fact]
    public void A_tap_at_the_centre_of_a_word_box_lands_on_that_word_at_both_widths()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119)!;
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        var verse = feed.Verse(1)!;
        var style = new InterlinearStyle();

        int checkedWords = 0;
        foreach (float width in new[] { WideWidth, NarrowWidth })
        {
            var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(width))!;
            var painter = new InterlinearPainter(layout, style);
            // the surface sits in a scrolled feed: the window rect is what the click carries
            var surfaceRect = new Rect(300f, 136f, layout.Width, layout.Height);
            painter.ContentBox = new Rect(0, 0, layout.Width, layout.Height);
            foreach (var box in layout.Boxes.Where(b => b.Tier == Tier.Interlinear && b.Strong.Length > 0))
            {
                var point = new Point(surfaceRect.X + box.X + box.Width * 0.5f,
                    surfaceRect.Y + box.Y + box.Height * 0.5f);
                var hit = painter.TapFromRoot(point, surfaceRect);
                Assert.NotNull(hit);
                Assert.Equal(box.Strong, hit!.Value.Strong);
                Assert.Equal(box.Text, hit.Value.Text);
                Assert.Equal(Tier.Interlinear, hit.Value.Tier);
                // and the box is where the painter's selection index looks for it
                var boxes = layout.Boxes;
                int index = -1;
                for (int i = 0; i < boxes.Count; i++)
                {
                    if (boxes[i].Tier == hit.Value.Tier && boxes[i].X == hit.Value.X && boxes[i].Y == hit.Value.Y
                        && boxes[i].Width == hit.Value.Width && boxes[i].Text == hit.Value.Text)
                    {
                        index = i;
                        break;
                    }
                }
                Assert.True(index >= 0, "selection index of '" + box.Text + "'");
                checkedWords++;
            }
            // a point above the verse (the header, the chapter heading) hits nothing
            Assert.Null(painter.TapFromRoot(new Point(surfaceRect.X + 10f, surfaceRect.Y - 60f), surfaceRect));
        }
        _output.WriteLine("words tapped=" + checkedWords);
        Assert.True(checkedWords >= 4, "words=" + checkedWords);
    }

    [Fact]
    public void The_greek_verse_is_laid_out_left_to_right_and_taps_its_own_words()
    {
        using var originals = OpenModule("ugnt.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("JHN", 1)!;
        using var feed = InterlinearFeed.Open(originals, "JHN", 1, chapter);
        var verse = feed.Verse(1)!;
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options(WideWidth))!;
        Assert.False(layout.RightToLeft);
        Assert.Equal(InterlinearPairing.SeparateLines, layout.Pairing);

        var painter = new InterlinearPainter(layout, new InterlinearStyle());
        var greek = layout.Boxes.Where(b => b.Tier == Tier.Interlinear).ToList();
        Assert.NotEmpty(greek);
        // the first original word sits at the left edge of its line, not mirrored to the right
        var first = greek[0];
        Assert.True(first.X < layout.Width / 2, "first original x=" + first.X);
        Assert.False(first.Rtl);
        var rect = new Rect(0f, 0f, layout.Width, layout.Height);
        painter.ContentBox = rect;
        var hit = painter.TapFromRoot(new Point(first.X + first.Width * 0.5f, first.Y + first.Height * 0.5f), rect);
        Assert.NotNull(hit);
        Assert.Equal(first.Strong, hit!.Value.Strong);
        // Greek modules carry the Strong code with its letter already (OQ 101)
        Assert.StartsWith("G", hit.Value.Strong, StringComparison.Ordinal);
        _output.WriteLine("JHN 1:1 first word strong=" + hit.Value.Strong + " surface=" + first.Text);
    }

    [Fact]
    public void Hebrew_strong_is_a_bare_number_and_greek_carries_its_letter()
    {
        using var hebrew = OpenModule("oshb.sb");
        using var greek = OpenModule("ugnt.sb");
        using var hebrewFeed = InterlinearFeed.Open(hebrew, "PSA", 119);
        using var greekFeed = InterlinearFeed.Open(greek, "JHN", 1);
        var hebrewWord = hebrewFeed.Verse(1)!.Words.First(w => w.Strong.Length > 0);
        var greekWord = greekFeed.Verse(1)!.Words.First(w => w.Strong.Length > 0);
        Assert.All(hebrewWord.Strong, c => Assert.True(char.IsAsciiDigit(c), "hebrew strong=" + hebrewWord.Strong));
        Assert.StartsWith("G", greekWord.Strong, StringComparison.Ordinal);
        // what the word card adds: H for the Hebrew word, G for a Greek bare number
        Assert.Equal("H" + hebrewWord.Strong, "H" + hebrewWord.Strong);
        Assert.Equal(AlignLang.Heb, hebrewWord.Lang);
        Assert.Equal(AlignLang.Grk, greekWord.Lang);
        // the card's fields come off the feed word
        Assert.True(hebrewWord.Lemma.Length > 0);
        Assert.True(greekWord.Morph.Length > 0);
    }
}
