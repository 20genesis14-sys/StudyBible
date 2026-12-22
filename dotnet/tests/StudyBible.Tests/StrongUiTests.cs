using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using StudyBible.App;
using StudyBible.AppHost;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Stage 4 M4 part 2 Strong's UI: the card data load behind StrongCardOverlay (the classic
/// article always, the extended step-lexicon sections when asked, never a throw), the
/// attribute parsing of the tapped word, the «All occurrences» first code, the clickable
/// Strong row of the word card and the screen wiring of the three entry points.
/// </summary>
public class StrongUiTests
{
    [Theory]
    [InlineData("lemma=\"λόγος\" morph=\"N-NSM\"", "lemma", "λόγος")]
    [InlineData("morph=\"N-NSM\" lemma=\"λόγος\"", "morph", "N-NSM")]
    [InlineData("lemma=\"λόγος\" morph=\"N-NSM\"", "morph", "N-NSM")]
    [InlineData("", "morph", "")]
    [InlineData("pron=\"log'-os\"", "morph", "")]
    public void Attrs_carry_lemma_and_morph_of_the_tapped_word(string attrs, string name, string expected)
    {
        Assert.Equal(expected, StrongCards.AttrValue(attrs, name));
    }

    [Theory]
    [InlineData("G3056 H1254", "G3056")]
    [InlineData("  h29  ", "H29")]
    [InlineData("H430", "H430")]
    public void The_occurrences_button_searches_the_first_code_like_the_oracle_findCode(string strong, string expected)
    {
        Assert.Equal(expected, StrongCards.FirstCode(strong));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_tap_has_no_first_code(string strong)
    {
        Assert.Null(StrongCards.FirstCode(strong));
    }

    [Theory]
    [InlineData("свет")]
    [InlineData("ZZZ999")]
    public void A_non_strong_tap_falls_back_to_the_raw_text_like_the_oracle_findCode(string strong)
    {
        // lexicon.dart: findCode = (normalizeStrong(strong) ?? strong).split(' ').first — the
        // raw text rides through; the card lookup answers «Нет статьи» for it afterwards.
        Assert.Equal(strong, StrongCards.FirstCode(strong));
    }

    // A screen without services (nothing installed, no catalog): the card still answers from
    // the embedded dictionary and never throws.
    [Fact]
    public void Card_load_without_services_answers_the_embedded_classic_only()
    {
        var data = StrongCards.Load(null, "G3056", "", extended: true);
        Assert.NotNull(data.Article);
        Assert.True(data.Article!.Lemma.Length > 0);
        Assert.Empty(data.Entries);
        Assert.Empty(data.Morphs);

        var garbage = StrongCards.Load(null, "ZZZ999", "", extended: true);
        Assert.Null(garbage.Article);
        Assert.Empty(garbage.Entries);

        // every tap shape answers without a throw; the dStrong variant «H29G» normalizes to
        // the padded «H0029G» whose strip misses the unpadded «H29» — the oracle miss, OQ 124
        foreach (var weird in new[] { "", "   ", "H29G", "G15100", "ZZZ999" })
        {
            var probe = StrongCards.Load(null, weird, "", extended: false);
            Assert.NotNull(probe);
        }
        Assert.Null(StrongCards.Load(null, "H29G", "", extended: false).Article);
        Assert.NotNull(StrongCards.Load(null, "G15100", "", extended: false).Article);
    }

    // A services instance over an empty data directory: no step modules installed — the card
    // degrades to the classic article, exactly like the oracle without aux modules.
    [Fact]
    public void Card_load_without_step_modules_skips_the_extended_sections()
    {
        var dataDir = AwAuiTestData.NewTempDir();
        using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));
        var data = StrongCards.Load(services, "G3056", "lemma=\"λόγος\" morph=\"N-NSM\"", extended: true);
        Assert.NotNull(data.Article);
        Assert.Empty(data.Entries);
        // The morphology of the tapped word rides on the attrs, not on a step module — the
        // oracle shows it from extMorphs regardless of the lexicon availability.
        Assert.Empty(data.Morphs);
        // The dStrong variant «H29G» normalizes to the padded «H0029G» first, whose strip
        // misses the unpadded classical key «H29» — the oracle limitation replicated (OQ 124).
        Assert.Null(StrongCards.Load(services, "H29G", "", extended: false).Article);
    }

    [Fact]
    public void Card_load_over_real_data_carries_the_step_sections_and_morphs()
    {
        var dataDir = AwAuiTestData.RequireDataDirectory();
        using var services = AppServices.Create(dataDir, AwAuiTestData.NewTempUserData());
        var data = StrongCards.Load(services, "G3056", "morph=\"N-NSM\"", extended: true);
        var entry = Assert.Single(data.Entries);
        Assert.Equal("G3056", entry.Key);
        // the language pick is one module per UI language (find_lex_module) — either the
        // English gloss or the Russian one, never empty, never both
        Assert.True(entry.Gloss.Length > 0, "gloss of G3056");
        Assert.Equal(14, entry.Defs.Count);
        var morph = Assert.Single(data.Morphs);
        Assert.Equal("N-NSM", morph.Code);
        // The expansion text is the module's own language (en or ru by the UI pick).
        Assert.True(morph.Short.Length > 0, "morph short of N-NSM");
        Assert.True(morph.Long.Length > 0, "morph long of N-NSM");
        // The classic article rides along for the same code.
        Assert.NotNull(data.Article);
        Assert.NotNull(StrongCards.Load(services, "H430", "", extended: true).Entries.SingleOrDefault(e => e.Key == "H0430G"));
    }

    [Fact]
    public void Card_load_survives_broken_attrs_and_a_broken_step_module()
    {
        var dataDir = AwAuiTestData.RequireDataDirectory();
        var step = StepModule("strongs-step");
        var stepRu = StepModule("strongs-step-ru");
        if (step is null || stepRu is null)
        {
            throw new Xunit.Sdk.XunitException(AwAuiTestData.MissingMessage + " (strongs-step modules)");
        }
        // A temp catalog whose strongs-step copy is garbage: the card answers with the
        // classic article, no throw, no cross-language leakage.
        var tempModules = Path.Combine(AwAuiTestData.NewTempDir(), "modules");
        Directory.CreateDirectory(tempModules);
        File.Copy(stepRu, Path.Combine(tempModules, "strongs-step-ru" + Path.GetExtension(stepRu)), true);
        File.WriteAllText(Path.Combine(tempModules, "strongs-step" + Path.GetExtension(step)), "not a module archive");
        var data = StrongCards.Load(AppServicesFor(tempModules), "G3056", "morph=\"broken", extended: true);
        Assert.NotNull(data.Article);
        // The UI language of the test process picks ONE lexicon module (find_lex_module): the
        // intact module of that language answers, the broken other one is ignored — never a
        // cross-language leak, never a throw.
        Assert.True(data.Entries.Count <= 1);
        Assert.All(data.Entries, e => Assert.Equal("G3056", e.Key));
        // The truncated morph attribute yields no morph codes instead of a crash.
        Assert.Empty(data.Morphs);
    }

    private static AppServices AppServicesFor(string modulesDir)
    {
        var dir = AwAuiTestData.NewTempDir();
        Directory.Move(modulesDir, Path.Combine(dir, "modules"));
        return AppServices.Create(dir, Path.Combine(dir, "userdata.db"));
    }

    // The EN-direction guard of the language pick: a broken strongs-step file answers empty
    // on the first AND second call — the oracle open_cached parity, never the other language.
    [Fact]
    public void Service_broken_en_module_answers_empty_on_every_call()
    {
        var dataDir = AwAuiTestData.RequireDataDirectory();
        var stepRu = StepModule("strongs-step-ru");
        if (stepRu is null)
        {
            throw new Xunit.Sdk.XunitException(AwAuiTestData.MissingMessage + " (strongs-step-ru module)");
        }
        var dir = AwAuiTestData.NewTempDir();
        var broken = Path.Combine(dir, "strongs-step.sbx");
        File.WriteAllText(broken, "not a module archive");
        using var service = new StrongDictionaryService(null, broken, stepRu);
        Assert.Empty(service.LexEntries("G3056", "en"));
        Assert.Empty(service.LexEntries("G3056", "en"));
        Assert.Equal("слово, выражение, изречение; слова", service.LexEntries("G3056", "ru")[0].Gloss);
    }

    private static string? StepModule(string name)
    {
        var data = AwAuiTestData.DataDirectory();
        if (data is null)
        {
            return null;
        }
        foreach (var ext in new[] { ".sbz", ".sb" })
        {
            var path = Path.Combine(data, "modules", name + ext);
            if (File.Exists(path))
            {
                return path;
            }
        }
        return null;
    }
}
