// One-verse interlinear layout over the real modules (Stage 3 M6): every word boxed, no
// overlap inside a line, RTL mirror for Hebrew, niqqud and polytonic Greek kept, hit test
// into the Strong of a word. Data: oshb.sb PSA 119 (Hebrew) and ugnt.sb JHN 1 (Greek),
// translation engbsb.sb.
using System;
using System.Collections.Generic;
using System.Linq;
using StudyBible.App.Interlinear;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class InterlinearLayoutTests
{
    private const uint FontLatin = 0;
    private const uint FontHebrew = 1;

    private readonly ITestOutputHelper _output;

    public InterlinearLayoutTests(ITestOutputHelper output) => _output = output;

    internal static AwAuiTextShaper Shaper()
    {
        var shaper = new AwAuiTextShaper();
        shaper.AddFont(FontLatin, TestData.Bytes("StudyBible.Tests.GentiumBookPlus-Regular.ttf"));
        shaper.AddFont(FontHebrew, TestData.Bytes("StudyBible.Tests.NotoSerifHebrew.ttf"));
        return shaper;
    }

    internal static InterlinearLayoutOptions Options(float width = 390f) =>
        new(width, TranslationSize: 17f, InterlinearSize: 13f, VerseNumSize: 11f,
            SpaceWidth: 5f, TierGap: 2f, LineGap: 8f,
            TranslationFont: FontLatin, HebrewFont: FontHebrew, GreekFont: FontLatin);

    private static ModuleReader OpenModule(string name) =>
        ModuleReader.Open(AwAuiTestData.Require(AwAuiTestData.ModuleFile(name), "module " + name));

    private static InterlinearVerse HebrewVerse(ModuleReader module, ushort verse)
    {
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        return feed.Verse(verse) ?? throw new Xunit.Sdk.XunitException("no verse " + verse);
    }

    [Fact]
    public void Hebrew_verse_lays_out_the_translation_line_above_the_originals()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119)!;
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        var verse = feed.Verse(1)!;
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options())!;

        Assert.True(layout.RightToLeft);
        Assert.Equal(InterlinearPairing.SeparateLines, layout.Pairing);
        Assert.Equal<ushort>(1, layout.Verse);
        var boxes = layout.Boxes;
        var interlinear = boxes.Where(b => b.Tier == Tier.Interlinear).ToList();
        var translated = boxes.Where(b => b.Tier == Tier.Translation).ToList();
        Assert.NotEmpty(interlinear);
        Assert.NotEmpty(translated);
        var numbers = boxes.Where(b => b.Tier == Tier.VerseNum).ToList();
        Assert.Single(numbers);

        // every token of the verse is placed, once: the glued cluster text of the original
        // boxes carries exactly the words of the verse
        string placed = string.Concat(interlinear.Select(b => b.Text.Replace("\u2009", string.Empty)));
        string source = string.Concat(verse.Words.Select(w => w.Surface));
        Assert.Equal(source, placed);
        Assert.Equal(verse.Words.Count, interlinear.Sum(b => b.TokenIds.Count));

        // no pair is invented by position: the data has no word-level translation link, so
        // no translation box shares a stack with an original box
        var originalStacks = interlinear.Select(b => b.StackId).ToHashSet();
        Assert.DoesNotContain(translated, b => originalStacks.Contains(b.StackId));

        // the translation line comes first, the verse number rides on it
        Assert.True(translated.Max(b => b.Y + b.Height) <= interlinear.Min(b => b.Y),
            "translation line above the originals");
        Assert.Equal(1u, numbers[0].Verse);
        Assert.True(numbers[0].Y < interlinear.Min(b => b.Y), "verse number on the first line");

        // niqqud survives: the same number of combining marks reaches the boxes
        Assert.Equal(CountMarks(source), CountMarks(placed));
        Assert.True(CountMarks(placed) > 10, "marks=" + CountMarks(placed));
        foreach (var box in interlinear)
        {
            Assert.True(box.Rtl, "Hebrew box is rtl: " + box.Text);
            Assert.Equal(FontHebrew, box.FontId);
            Assert.True(box.Width > 0f && box.Height > 0f, "box " + box.Text);
            Assert.True(box.X >= -0.01f && box.X + box.Width <= layout.Width + 0.01f,
                "box " + box.Text + " x=" + box.X + " w=" + box.Width + " width=" + layout.Width);
        }

        // no overlap inside a line, in both tiers
        AssertNoOverlap(interlinear);
        AssertNoOverlap(translated);

        // right-to-left: inside the first line of the originals the first stack sits right
        // of the last one, and that line starts at the right edge (the dropped verse number
        // left no gap)
        var firstLine = interlinear.Where(b => Math.Abs(b.Y - interlinear.Min(x => x.Y)) < 0.01f)
            .OrderBy(b => b.StackId).ToList();
        Assert.True(firstLine.Count >= 2, "first line stacks=" + firstLine.Count);
        Assert.True(firstLine[0].X > firstLine[^1].X,
            "first word right, last word left: " + firstLine[0].X + " vs " + firstLine[^1].X);
        Assert.True(firstLine.Max(b => b.X + b.Width) > layout.Width - 6f,
            "originals line reaches the right edge: " + firstLine.Max(b => b.X + b.Width));

        // the translation line is left-to-right even over a Hebrew original
        var firstTranslationLine = translated.Where(b => Math.Abs(b.Y - translated.Min(x => x.Y)) < 0.01f)
            .OrderBy(b => b.StackId).ToList();
        Assert.True(firstTranslationLine.Count >= 2, "translation stacks=" + firstTranslationLine.Count);
        Assert.True(firstTranslationLine[1].X > firstTranslationLine[0].X, "translation line ltr");

        _output.WriteLine("PSA 119:1 he: boxes=" + boxes.Count + " lines="
            + boxes.Select(b => Math.Round(b.Y, 2)).Distinct().Count() + " height=" + layout.Height);
    }

    [Fact]
    public void Greek_verse_lays_out_left_to_right_with_strong_and_accents()
    {
        using var originals = OpenModule("ugnt.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("JHN", 1)!;
        using var feed = InterlinearFeed.Open(originals, "JHN", 1, chapter);
        var verse = feed.Verse(1)!;
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options())!;
        Assert.False(layout.RightToLeft);
        Assert.Equal(InterlinearPairing.SeparateLines, layout.Pairing);
        Assert.Equal<ushort>(1, layout.Verse);
        var interlinear = layout.Boxes.Where(b => b.Tier == Tier.Interlinear).ToList();
        var translated = layout.Boxes.Where(b => b.Tier == Tier.Translation).ToList();
        Assert.NotEmpty(interlinear);
        Assert.NotEmpty(translated);
        Assert.True(translated.Max(b => b.Y + b.Height) <= interlinear.Min(b => b.Y),
            "translation line above the originals");
        var originalStacks = interlinear.Select(b => b.StackId).ToHashSet();
        Assert.DoesNotContain(translated, b => originalStacks.Contains(b.StackId));
        foreach (var box in interlinear)
        {
            Assert.False(box.Rtl, "Greek box is ltr: " + box.Text);
            Assert.Equal(FontLatin, box.FontId);
            Assert.True(box.Strong.Length > 0, "strong of " + box.Text);
        }
        // accents survive the trip through the layout: ἀ and ῇ of ἄρχω, ᾗ
        string text = string.Concat(interlinear.Select(b => b.Text));
        Assert.Contains("ἀρχῇ", text);
        Assert.Contains("λόγος", text);
        // left-to-right: inside a line the first stack sits left of the last one
        var firstLine = interlinear.Where(b => Math.Abs(b.Y - interlinear[0].Y) < 0.01f)
            .OrderBy(b => b.StackId).ToList();
        Assert.True(firstLine.Count >= 2, "first line stacks=" + firstLine.Count);
        Assert.True(firstLine[0].X < firstLine[^1].X, "ltr order");
        AssertNoOverlap(interlinear);
        _output.WriteLine("JHN 1:1 gr: boxes=" + layout.Boxes.Count + " height=" + layout.Height
            + " first=" + interlinear[0].Text + " strong=" + interlinear[0].Strong);
    }

    [Fact]
    public void Gloss_module_pairs_each_original_word_with_its_own_gloss()
    {
        // int_en states the word-by-word translation itself: every token carries a gloss,
        // so that is the only pairing the layout uses — no position guessing.
        using var originals = OpenModule("int_en.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("MAT", 1)!;
        using var feed = InterlinearFeed.Open(originals, "MAT", 1, chapter);
        var verse = feed.Verse(1)!;
        Assert.Equal(8, verse.Words.Count);
        foreach (var word in verse.Words)
        {
            Assert.True(word.Gloss.Length > 0, "gloss of " + word.Surface);
        }
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options())!;
        Assert.Equal(InterlinearPairing.Gloss, layout.Pairing);
        Assert.False(layout.RightToLeft);
        var interlinear = layout.Boxes.Where(b => b.Tier == Tier.Interlinear).ToList();
        var translated = layout.Boxes.Where(b => b.Tier == Tier.Translation).ToList();
        Assert.Equal(verse.Words.Count, interlinear.Count);
        Assert.Equal(verse.Words.Count, translated.Count);
        for (int i = 0; i < verse.Words.Count; i++)
        {
            Assert.Equal(verse.Words[i].Surface, interlinear[i].Text);
            Assert.Equal(verse.Words[i].Gloss, translated[i].Text);
            Assert.Equal(interlinear[i].StackId, translated[i].StackId);
            Assert.True(translated[i].Y < interlinear[i].Y, "gloss above its word");
            Assert.Equal(translated[i].X, interlinear[i].X);
        }
        Assert.Equal("Book", translated[0].Text);
        Assert.Equal("of origin", translated[1].Text);
        Assert.Equal("of Abraham.", translated[7].Text);
        // the gloss tier wins over the translation verse text of the reading module
        Assert.DoesNotContain(translated, b => b.Text is "In" or "the" or "beginning" or "genealogy");
        AssertNoOverlap(translated);
        AssertNoOverlap(interlinear);
        Assert.Single(layout.Boxes, b => b.Tier == Tier.VerseNum);
    }

    [Fact]
    public void Verse_without_translation_gives_every_original_word_its_own_stack()
    {
        using var module = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var verse = feed.Verse(11)!;
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options())!;
        var interlinear = layout.Boxes.Where(b => b.Tier == Tier.Interlinear).ToList();
        Assert.Equal(InterlinearPairing.OriginalsOnly, layout.Pairing);
        Assert.Equal(verse.Words.Count, interlinear.Count);
        Assert.DoesNotContain(layout.Boxes, b => b.Tier == Tier.Translation);
        Assert.Single(layout.Boxes, b => b.Tier == Tier.VerseNum);
        for (int i = 0; i < verse.Words.Count; i++)
        {
            Assert.Equal(verse.Words[i].Surface, interlinear[i].Text);
            Assert.Equal(verse.Words[i].Strong, interlinear[i].Strong);
        }
        Assert.True(layout.Height > 0f);
    }

    [Fact]
    public void Laying_out_the_same_verse_twice_gives_the_same_geometry()
    {
        using var module = OpenModule("oshb.sb");
        var verse = HebrewVerse(module, 105);
        var options = Options();
        var first = InterlinearLayout.LayoutVerse(verse, Shaper(), options)!;
        var second = InterlinearLayout.LayoutVerse(verse, Shaper(), options)!;
        Assert.Equal(first.Boxes.Count, second.Boxes.Count);
        for (int i = 0; i < first.Boxes.Count; i++)
        {
            Assert.Equal(first.Boxes[i].Text, second.Boxes[i].Text);
            Assert.Equal(first.Boxes[i].X, second.Boxes[i].X);
            Assert.Equal(first.Boxes[i].Y, second.Boxes[i].Y);
            Assert.Equal(first.Boxes[i].Width, second.Boxes[i].Width);
        }
    }

    [Fact]
    public void Hit_test_finds_the_word_box_and_never_the_verse_number()
    {
        using var originals = OpenModule("ugnt.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("JHN", 1)!;
        using var feed = InterlinearFeed.Open(originals, "JHN", 1, chapter);
        var verse = feed.Verse(1)!;
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options())!;
        Assert.Contains(layout.Boxes, b => b.Tier == Tier.VerseNum);
        Assert.Contains(layout.Boxes, b => b.Tier == Tier.Translation);

        var numberBox = layout.Boxes.First(b => b.Tier == Tier.VerseNum);
        Assert.Null(TierComposer.HitTest(layout.Layout,
            numberBox.X + numberBox.Width * 0.5f, numberBox.Y + numberBox.Height * 0.5f, 0f));

        foreach (var box in layout.Boxes.Where(b => b.Tier != Tier.VerseNum))
        {
            int? index = TierComposer.HitTest(layout.Layout,
                box.X + box.Width * 0.5f, box.Y + box.Height * 0.5f, 0f);
            Assert.True(index is not null, "hit inside " + box.Text);
            var hit = layout.Boxes[index!.Value];
            Assert.Equal(box.Text, hit.Text);
            Assert.Equal(box.StackId, hit.StackId);
        }

        // a tap on the original word reports its Strong, a tap below it still does with slop
        var original = layout.Boxes.First(b => b.Tier == Tier.Interlinear && b.Strong.Length > 0);
        var painter = new InterlinearPainter(layout, new InterlinearStyle());
        var tap = painter.Hit(original.X + original.Width * 0.5f, original.Y + original.Height * 0.5f);
        Assert.NotNull(tap);
        Assert.Equal(original.Strong, tap!.Value.Strong);
        var below = painter.Hit(original.X + original.Width * 0.5f, original.Y + original.Height + 3f);
        Assert.NotNull(below);
        Assert.Equal(original.Strong, below!.Value.Strong);
        Assert.Null(painter.Hit(original.X + original.Width * 0.5f, layout.Height + 40f));
    }

    [Fact]
    public void Translation_words_glue_standalone_punctuation_to_the_word_before()
    {
        Assert.Equal(new[] { "Бог,", "свет.", "И", "тьма" },
            InterlinearLayout.TranslationWords("Бог , свет. И тьма"));
        Assert.Equal(new[] { "Blessed", "are", "those" },
            InterlinearLayout.TranslationWords("  Blessed   are\tthose "));
        Assert.Empty(InterlinearLayout.TranslationWords("   "));
    }

    [Fact]
    public void Verse_number_is_placed_as_its_own_muted_box()
    {
        using var module = OpenModule("oshb.sb");
        var verse = HebrewVerse(module, 3);
        var layout = InterlinearLayout.LayoutVerse(verse, Shaper(), Options())!;
        var number = Assert.Single(layout.Boxes, b => b.Tier == Tier.VerseNum);
        Assert.Equal("3", number.Text);
        Assert.Equal(uint.MaxValue, number.StackId);
        Assert.Equal(FontLatin, number.FontId);
    }

    [Fact]
    public void Layout_verses_lays_out_only_the_verses_it_is_given()
    {
        using var module = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var shaper = Shaper();
        var options = Options();
        var visible = new ushort[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        var laid = InterlinearLayout.LayoutVerses(feed, visible, shaper, options);
        Assert.Equal(visible.Length, laid.Count);
        Assert.Equal(visible, laid.Select(x => x.Verse).ToArray());
        Assert.Equal(visible.Length, feed.VerseBuilds);
        Assert.Equal(1, feed.VerseListReads);
        // 10 visible verses of a 176 verse chapter: one window of 16, never the whole chapter
        Assert.Equal(1, feed.VerseReads);
        Assert.Contains(feed.Verses, v => v > 100);
        Assert.Equal(visible.Length, feed.VerseBuilds);
    }

    private static int CountMarks(string text)
    {
        int marks = 0;
        foreach (char c in text)
        {
            if (c >= '\u0591' && c <= '\u05C7')
            {
                marks++;
            }
        }
        return marks;
    }

    private static void AssertNoOverlap(List<WordBox> boxes)
    {
        foreach (var line in boxes.GroupBy(b => Math.Round(b.Y, 2)))
        {
            var ordered = line.OrderBy(b => b.X).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                float right = ordered[i - 1].X + ordered[i - 1].Width;
                Assert.True(right <= ordered[i].X + 0.01f,
                    "overlap in line " + line.Key + ": [" + ordered[i - 1].Text + "] ends "
                    + right + ", [" + ordered[i].Text + "] starts " + ordered[i].X);
            }
        }
    }
}
