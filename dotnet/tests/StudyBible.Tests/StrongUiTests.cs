using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwAUI.UI;
using Div = StudyBible.AppHost.Div;
using StudyBible.App;
using StudyBible.AppHost;
using StudyBible.Core;
using StudyBible.Data;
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
        // the padded «H0029G» and — OQ 124 fixed (owner 2026-12-22) — unpads to the base «H29»
        foreach (var weird in new[] { "", "   ", "H29G", "G15100", "ZZZ999" })
        {
            var probe = StrongCards.Load(null, weird, "", extended: false);
            Assert.NotNull(probe);
        }
        Assert.NotNull(StrongCards.Load(null, "H29G", "", extended: false).Article);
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
        // The dStrong variant «H29G» normalizes to the padded «H0029G» first, then strips and
        // unpads to the classical key «H29» — the oracle bug fixed per owner decision (OQ 124).
        Assert.NotNull(StrongCards.Load(services, "H29G", "", extended: false).Article);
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

    // ------------------------------------------------------------ component view + gate

    [Fact]
    public void Gate_stale_load_ticket_never_lands()
    {
        var gate = new StrongCardLoadGate();
        gate.Mount();
        int first = gate.Next();
        Assert.True(gate.IsCurrent(first));
        int second = gate.Next();
        // The stale ticket of an older load is refused; the newest one passes.
        Assert.False(gate.IsCurrent(first));
        Assert.True(gate.IsCurrent(second));
        // Nothing lands after an unmount, and the unmount also invalidates the open ticket.
        gate.Unmount();
        Assert.False(gate.IsCurrent(second));
        Assert.False(gate.IsCurrent(gate.Next()));
    }

    [Fact]
    public void View_renders_header_and_loading_line_before_the_data_lands()
    {
        Node node = StrongCardView.Build("G3056", " λόγος ", allowFindVerses: true, loading: true,
            data: null, close: () => { }, find: () => { });
        var texts = Texts(node);
        Assert.Contains("G3056", texts);
        Assert.Contains("«λόγος»", texts); // the word is trimmed and quoted (oracle showStrongCard header)
        Assert.True(texts.Contains("Загружаю словарь…") || texts.Contains("Loading lexicon…"), "loading line");
        // The header and the button are outside the loading state; the body has no sections yet.
        Assert.Single(DivsByClass(node, "sb-strong-find"));
        Assert.Empty(DivsByClass(node, "sb-strong-entry"));
        Assert.Empty(DivsByClass(node, "sb-strong-line"));
    }

    [Fact]
    public void View_hides_the_find_button_when_the_host_does_not_allow_it()
    {
        Node node = StrongCardView.Build("G3056", "G3056", allowFindVerses: false, loading: false,
            data: new StrongCardData(null, Array.Empty<StrongLexEntry>(), Array.Empty<StrongMorphEntry>()),
            close: () => { }, find: () => { });
        Assert.Empty(DivsByClass(node, "sb-strong-find"));
    }

    [Fact]
    public void View_renders_the_extended_sections_of_the_oracle_card()
    {
        var entry = new StrongLexEntry(
            "G3056", "G3056", "G3056", "λόγος", "lógos", "n.f.", "word", "sense-label", "sense-domain",
            string.Empty, string.Empty, string.Empty, 10,
            new[] { new StrongLexDef("bdb-full", "PD", "def one") },
            new[] { new StrongLxxEquivalent("G2316", 1988, 5, "θεός", "theos", "God") });
        var data = new StrongCardData(
            null,
            new[] { entry },
            new[] { new StrongMorphEntry("N-NSM", "Noun", "Noun Nominative") });
        Node node = StrongCardView.Build("G3056", "λόγος", allowFindVerses: true, loading: false,
            data: data, close: () => { }, find: () => { });
        var texts = Texts(node);
        Assert.Contains("G3056  ·  λόγος  ·  lógos", texts);
        Assert.Contains(texts, t => t.StartsWith("N-NSM: ", StringComparison.Ordinal));
        Assert.Contains("word", texts);        // STEPBible gloss
        Assert.Contains("sense-label", texts);
        Assert.Contains("sense-domain", texts);
        Assert.Contains("θεός (G2316) — God", texts); // LXX row of the oracle
        Assert.Contains("bdb-full (PD)", texts);      // def label «src (lic)»
        Assert.Contains("def one", texts);
        Assert.Equal(1, CountByClass(node, "sb-strong-entry"));
    }

    [Fact]
    public void View_renders_the_classic_article_when_the_step_lexicon_has_no_entries()
    {
        var article = new StrongArticle(
            "G3056", "λόγος", "lógos", "n.f.", "log'-os", new[] { "word", "saying" },
            "from G3004", "something said", ":--account, cause");
        Node node = StrongCardView.Build("G3056", "λόγος", allowFindVerses: false, loading: false,
            data: new StrongCardData(article, Array.Empty<StrongLexEntry>(), Array.Empty<StrongMorphEntry>()),
            close: () => { }, find: () => { });
        var texts = Texts(node);
        Assert.Contains("λόγος  ·  lógos  ·  log'-os", texts); // lemma · xlit · pron
        Assert.Contains("n.f.", texts);   // Part of speech
        Assert.Contains("something said", texts); // Definition
        Assert.Contains("• word", texts); // def bullets
        Assert.Contains("• saying", texts);
        Assert.Contains("from G3004", texts); // Derivation
        Assert.Contains(":--account, cause", texts); // In KJV
        Assert.True(texts.Contains("Часть речи") || texts.Contains("Part of speech"), "pos label");
        Assert.True(texts.Contains("Определение") || texts.Contains("Definition"), "expl label");
        Assert.True(texts.Contains("Происхождение") || texts.Contains("Derivation"), "deriv label");
        Assert.True(texts.Contains("В KJV") || texts.Contains("In KJV"), "kjv label");
    }

    [Fact]
    public void View_shows_the_no_entry_notice_when_neither_dictionary_answers()
    {
        Node node = StrongCardView.Build("G9999", "слово", allowFindVerses: true, loading: false,
            data: new StrongCardData(null, Array.Empty<StrongLexEntry>(), Array.Empty<StrongMorphEntry>()),
            close: () => { }, find: () => { });
        var texts = Texts(node);
        // The oracle notice carries the tapped code: «Нет статьи G9999 в словаре.»
        Assert.True(
            texts.Contains("Нет статьи G9999 в словаре.") || texts.Contains("No lexicon entry for G9999."),
            "notice texts: " + string.Join(" | ", texts));
        Assert.Equal(0, CountByClass(node, "sb-strong-entry"));
        Assert.Equal(1, CountByClass(node, "sb-strong-missing"));
    }

    [Fact]
    public void View_button_backdrop_and_close_fire_their_callbacks()
    {
        int closes = 0;
        int finds = 0;
        Node node = StrongCardView.Build("G3056 H1254", "λόγος", allowFindVerses: true, loading: true,
            data: null, close: () => closes++, find: () => finds++);
        Click(DivsByClass(node, "sb-strong-find").Single());
        Assert.Equal(1, finds);
        Assert.Equal(0, closes);
        Click(DivsByClass(node, "sb-study-close").Single());
        Assert.Equal(1, closes);
        Click((Div)node); // backdrop tap closes the sheet
        Assert.Equal(2, closes);
        Assert.Equal(1, finds);
    }

    [Fact]
    public void SearchLocation_carries_the_first_code_like_the_oracle_findCode()
    {
        Assert.Equal("/search?q=G3056", StrongCards.SearchLocation("G3056"));
        Assert.Equal("/search?q=G3056", StrongCards.SearchLocation("G3056 H1254"));
        Assert.Equal("/search?q=H29", StrongCards.SearchLocation("h29"));
        Assert.Equal("/search?q=", StrongCards.SearchLocation("   "));
    }

    // ------------------------------------------------------------ wiring slices (AppHost sources)

    private static string Source(string name)
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir.Length > 0; i++)
        {
            string candidate = Path.Combine(dir, "src", "StudyBible.AppHost", name);
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }
            dir = Path.GetDirectoryName(dir) ?? string.Empty;
        }
        string repo = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "src", "StudyBible.AppHost", name));
        return File.ReadAllText(repo);
    }

    [Fact]
    public void The_component_drives_the_view_the_gate_and_the_router()
    {
        string card = Source("StrongCard.cs");
        // the component builds through the tested view and the tested gate
        Assert.Contains("StrongCardView.Build(", card, StringComparison.Ordinal);
        Assert.Contains("private readonly StrongCardLoadGate _gate = new();", card, StringComparison.Ordinal);
        Assert.Contains("_gate.IsCurrent(seq)", card, StringComparison.Ordinal);
        // «All occurrences»: close first, then GoAsync with the tested location
        int onFindAt = card.IndexOf("private void OnFind(Router router)", StringComparison.Ordinal);
        Assert.True(onFindAt > 0, "OnFind not found");
        string onFind = card.Substring(onFindAt);
        Assert.Contains("OnClose?.Invoke();", onFind, StringComparison.Ordinal);
        Assert.Contains("_ = router.GoAsync(StrongCards.SearchLocation(Strong));", onFind, StringComparison.Ordinal);
        // no host may skip the services delegate — without it the card loses the overlay
        string search = Source("SearchScreen.cs");
        Assert.Contains("new StrongCardOverlay", search, StringComparison.Ordinal);
        Assert.Contains("Services = () => ReaderSession.Services", search, StringComparison.Ordinal);
        Assert.Contains("OnClick = _ => OpenStrongCard(strongNumber, strongNumber)", search, StringComparison.Ordinal);
        Assert.Contains("this.UseQueryParams().GetString(\"q\"", search, StringComparison.Ordinal);
        string history = Source("ReadingHistoryScreen.cs");
        Assert.Contains("Services = () => ReaderSession.Services", history, StringComparison.Ordinal);
        Assert.Contains("row.OnClick = _ => _dictCard.Value = new StrongCardReq(strong, word, string.Empty);", history, StringComparison.Ordinal);
        Assert.Contains("AllowFindVerses = true", history, StringComparison.Ordinal);
        string reading = Source("ReadingScreen.cs");
        string wordCard = Slice(reading, "private Node BuildWordCard", "private void OpenStrongCardFromWord");
        Assert.Contains("ClearWordCard, OpenStrongCardFromWord", wordCard, StringComparison.Ordinal);
        string open = Slice(reading, "private void OpenStrongCardFromWord", "private Node BuildStrongCardOverlay");
        Assert.Contains("TouchDictHistory(strong, _wordBox.Text)", open, StringComparison.Ordinal);
        Assert.Contains("StrongLabel(_wordBox.Strong, hebrew)", open, StringComparison.Ordinal);
        string interlinear = Source("ReadingInterlinear.cs");
        Assert.Contains("sb-word-strong", interlinear, StringComparison.Ordinal);
        Assert.Contains("ev.StopPropagation();", interlinear, StringComparison.Ordinal);
        Assert.Contains("onStrong()", interlinear, StringComparison.Ordinal);
        string styles = Source("ShellStyles.cs");
        Assert.Contains(".sb-strong-overlay {", styles, StringComparison.Ordinal);
        Assert.Contains(".sb-strong-sheet {", styles, StringComparison.Ordinal);
    }

    private static string Slice(string text, string from, string to)
    {
        int start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, "slice start not found: " + from);
        int end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        Assert.True(end > start, "slice end not found: " + to);
        return text.Substring(start, end - start);
    }

    private static List<string> Texts(Node node) =>
        Descendants(node).OfType<Text>().Select(t => t.Content ?? string.Empty).ToList();

    private static List<Div> DivsByClass(Node node, string cssClass) =>
        Descendants(node).OfType<Div>()
            .Where(d => HasClass(d.Class, cssClass))
            .ToList();

    private static int CountByClass(Node node, string cssClass) =>
        Descendants(node).Count(n => n switch
        {
            Div d => HasClass(d.Class, cssClass),
            Text t => HasClass(t.Class, cssClass),
            _ => false,
        });

    private static bool HasClass(object? value, string cssClass) =>
        (value?.ToString() ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(cssClass, StringComparer.Ordinal);

    private static IEnumerable<Node> Descendants(Node node)
    {
        yield return node;
        if (node is Div div)
        {
            foreach (Node child in div.Children)
            {
                foreach (Node deeper in Descendants(child))
                {
                    yield return deeper;
                }
            }
        }
    }

    // Fires a node's click handler with a default event: the handlers read StopPropagation
    // only on the sheet, whose own handler swallows the tap — default is enough here.
    private static void Click(Div node)
    {
        var handler = node.OnClick;
        Assert.NotNull(handler);
        var parameters = handler!.Method.GetParameters();
        // The handlers of the button, the close mark and the backdrop ignore the event: a
        // class-typed PointerEvent cannot be default-constructed, null is the natural value.
        object? argument = parameters.Length > 0
            ? (parameters[0].ParameterType.IsValueType ? Activator.CreateInstance(parameters[0].ParameterType) : null)
            : null;
        handler.DynamicInvoke(argument);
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
