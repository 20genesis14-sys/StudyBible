using System.Linq;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Chapter read-aloud script (Stage 4 M5): the queue of verses the reader speaks, matching
/// the Flutter oracle (lib/reader/chapter_renderer.dart _plainVerses, lib/reader/reader_controller.dart
/// _ttsLang) — plain verse text without headings, notes or the superscription, with the
/// pronunciation dictionary and the dictionary stresses applied to a Russian chapter only.
/// </summary>
public class TtsScriptTests
{
    private static Chapter Sample() => new()
    {
        Number = 1,
        Blocks =
        {
            new Block { Marker = "d", Spans = { new Span.Text("Надписание", string.Empty, string.Empty) } },
            new Block { Marker = "s1", Spans = { new Span.Text("Заголовок раздела", string.Empty, string.Empty) } },
            new Block
            {
                Marker = "p",
                Spans =
                {
                    new Span.Verse(1),
                    new Span.Text("В начале сотворил Бог", string.Empty, string.Empty),
                    new Span.Note('f', "а", "сноска не читается", string.Empty),
                    new Span.Text(" небо и землю.", string.Empty, string.Empty),
                    new Span.Verse(2),
                    new Span.Note('x', "б", "ссылка", string.Empty),
                    new Span.Verse(3),
                    new Span.Text("И сказал Бог: да будет свет.", string.Empty, string.Empty),
                },
            },
        },
    };

    [Fact]
    public void Queue_keeps_plain_verse_text_without_headings_notes_and_superscription()
    {
        var lines = TtsScript.FromChapter(Sample(), "en");

        Assert.Equal(new ushort[] { 1, 3 }, lines.Select(l => l.Verse));
        Assert.Equal("В начале сотворил Бог небо и землю.", lines[0].Text);
        Assert.Equal("И сказал Бог: да будет свет.", lines[1].Text);
    }

    [Fact]
    public void Russian_chapter_gets_the_dictionary_pronunciation_and_stresses()
    {
        var ch = new Chapter
        {
            Number = 1,
            Blocks =
            {
                new Block
                {
                    Marker = "p",
                    Spans =
                    {
                        new Span.Verse(1),
                        new Span.Text("Иисус и Давид", string.Empty, string.Empty),
                    },
                },
            },
        };

        var lines = TtsScript.FromChapter(ch, "ru", DictAccentor.Builtin, PronounceDict.Base);

        // Both names come from the pronunciation dictionary with their stress mark, and the
        // accentor leaves a word that already carries one alone.
        Assert.Single(lines);
        Assert.Equal("Иису́с и Дави́д", lines[0].Text);
    }

    [Fact]
    public void Russian_chapter_words_from_the_stress_lexicon_are_accented()
    {
        var lines = TtsScript.FromChapter(Sample(), "ru", DictAccentor.Builtin, PronounceDict.Base);

        Assert.Equal(2, lines.Count);
        Assert.Contains(AccentMark.Char, lines[0].Text);
        Assert.DoesNotContain("Надписание", string.Join(" ", lines.Select(l => l.Text)));
        Assert.DoesNotContain("Заголовок", string.Join(" ", lines.Select(l => l.Text)));
    }

    [Fact]
    public void Accents_can_be_switched_off_for_a_russian_chapter()
    {
        var lines = TtsScript.FromChapter(Sample(), "ru", DictAccentor.Builtin, PronounceDict.Base, accent: false);

        Assert.DoesNotContain(AccentMark.Char, lines[0].Text);
        Assert.Equal("В начале сотворил Бог небо и землю.", lines[0].Text);
    }

    [Fact]
    public void English_chapter_is_read_without_accents()
    {
        var ch = new Chapter
        {
            Number = 1,
            Blocks =
            {
                new Block
                {
                    Marker = "p",
                    Spans =
                    {
                        new Span.Verse(1),
                        new Span.Text("In the beginning God created the heaven and the earth.", string.Empty, string.Empty),
                    },
                },
            },
        };

        var lines = TtsScript.FromChapter(ch, "en", DictAccentor.Builtin, PronounceDict.Base);

        Assert.Single(lines);
        Assert.Equal("In the beginning God created the heaven and the earth.", lines[0].Text);
    }

    [Fact]
    public void Language_tags_follow_the_oracle_table()
    {
        // The full switch of lib/reader/reader_controller.dart _ttsLang.
        Assert.Equal("he-IL", TtsScript.LanguageTag("he"));
        Assert.Equal("he-IL", TtsScript.LanguageTag("hbo"));
        Assert.Equal("he-IL", TtsScript.LanguageTag("arc"));
        Assert.Equal("el-GR", TtsScript.LanguageTag("grc"));
        Assert.Equal("el-GR", TtsScript.LanguageTag("el"));
        Assert.Equal("en-US", TtsScript.LanguageTag("en"));
        Assert.Equal("ru-RU", TtsScript.LanguageTag("ru"));
        Assert.Equal("ru-RU", TtsScript.LanguageTag("de"));
        Assert.Equal("ru-RU", TtsScript.LanguageTag(null));
        // Only the Russian text gets the dictionary stresses; the Hebrew and Greek
        // originals are read with their own voices, not with the Russian one.
        Assert.True(TtsScript.IsAccented("ru"));
        Assert.False(TtsScript.IsAccented("en"));
        Assert.False(TtsScript.IsAccented("hbo"));
        Assert.False(TtsScript.IsAccented("grc"));
    }

    [Fact]
    public void Hebrew_chapter_is_read_without_the_russian_dictionary()
    {
        var ch = new Chapter
        {
            Number = 1,
            Blocks =
            {
                new Block
                {
                    Marker = "p",
                    Spans =
                    {
                        new Span.Verse(1),
                        new Span.Text("בְּרֵאשִׁית בָּרָא", string.Empty, string.Empty),
                    },
                },
            },
        };

        var lines = TtsScript.FromChapter(ch, "hbo", DictAccentor.Builtin, PronounceDict.Base);

        Assert.Single(lines);
        Assert.Equal("בְּרֵאשִׁית בָּרָא", lines[0].Text);
        Assert.Equal("he-IL", TtsScript.LanguageTag("hbo"));
    }

    [Fact]
    public void The_utterance_watchdog_scales_with_the_length_of_the_phrase_and_the_rate()
    {
        // 150 chars -> 15.2 s at rate 1.0 in the PKJ110 log (22.2 chars/s at engine rate 0.45):
        // the watchdog gives three times the expected phrase plus a floor of a minute.
        Assert.Equal(60000, TtsScript.UtteranceTimeoutMs(12, 1.0));
        Assert.Equal(60000, TtsScript.UtteranceTimeoutMs(150, 1.0));
        Assert.Equal(117418, TtsScript.UtteranceTimeoutMs(391, 1.0));

        // The longest verse of the Russian canon (Est. 8:9, 391 chars) at the slow end of the
        // slider sounds 65 s — the flat 60 s watchdog used to reject it; now it gets 195 s.
        int estherSlow = TtsScript.UtteranceTimeoutMs(391, 0.6);
        Assert.Equal(195696, estherSlow);
        Assert.True(estherSlow > 60000);
        Assert.True(TtsScript.UtteranceTimeoutMs(391, 0.6) > TtsScript.UtteranceTimeoutMs(391, 1.0));
        Assert.True(TtsScript.UtteranceTimeoutMs(391, 1.0) > TtsScript.UtteranceTimeoutMs(150, 1.0));

        // Never under a minute, never over ten, and a nonsense rate falls back to the default.
        Assert.Equal(60000, TtsScript.UtteranceTimeoutMs(0, 1.0));
        Assert.Equal(60000, TtsScript.UtteranceTimeoutMs(50, double.NaN));
        Assert.Equal(600000, TtsScript.UtteranceTimeoutMs(100000, 1.6));
    }

    [Fact]
    public void Engine_rate_is_the_stored_multiplier_over_045_and_stays_in_range()
    {
        Assert.Equal(0.45, TtsScript.EngineRate(1.0), 3);
        Assert.Equal(0.27, TtsScript.EngineRate(0.6), 3);
        Assert.Equal(0.72, TtsScript.EngineRate(1.6), 3);
        // A stored value outside the reader range is clamped before the multiplier.
        Assert.Equal(0.72, TtsScript.EngineRate(9.0), 3);
        Assert.Equal(0.45, TtsScript.EngineRate(double.NaN), 3);
    }
}
