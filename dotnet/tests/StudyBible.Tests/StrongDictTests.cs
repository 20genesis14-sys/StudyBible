using System;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Strong dictionary tests (Stage 4 M4 part 1): the classic EN+RU merge of lexicon.dart,
/// the card fallback chain, the step-lexicon lookup chain (exact → pad4 → lex_base), LXX
/// equivalents and the language pick — synthetic fixtures everywhere, plus real-data golden
/// pins when STUDYBIBLE_DATA is present (golden captured from the oracle tables by the
/// python probe of .empryo/tmp/strongs/oracle-step-dump.json).
/// </summary>
public class StrongDictTests
{
    private const string EnJson = """
    {
      "G3056": {"lemma": "λόγος", "xlit": "lógos", "pron": "log'-os", "deriv": "from G3004", "expl": "something said", "kjv": ":--account, cause", "defs": ["word", "saying"]},
      "H29": {"lemma": "אֲבִיָּה", "xlit": "Abiyah", "pos": "n-pr-m", "expl": "father of worship", "kjv": "Abijah"}
    }
    """;

    private const string RuJson = """
    {
      "G3056": {"lemma": "λόγος", "xlit": "lógos", "pron": "", "defs": ["Слово, выражение."], "expl": "Слово, выражение, изречение.", "kjv": ""},
      "H1": {"lemma": "אָב", "expl": "отец"}
    }
    """;

    [Fact]
    public void Classic_merge_overlay_semantics_of_lexicon_dart()
    {
        var lex = new ClassicStrongLexicon(EnJson, RuJson);
        Assert.True(lex.HasRussian);
        var g = lex.Find("G3056");
        Assert.NotNull(g);
        // Russian replaces expl/lemma; empty Russian fields fall back to English.
        Assert.Equal("Слово, выражение, изречение.", g!.Expl);
        Assert.Equal("λόγος", g.Lemma);
        Assert.Equal("log'-os", g.Pron); // empty in ru — English survives
        Assert.Equal(":--account, cause", g.Kjv); // empty in ru — English survives
        Assert.Equal("from G3004", g.Deriv); // never carried by the overlay
        Assert.Equal(new[] { "word", "saying" }, g.Defs); // bullets stay English even when ru has defs
        // A key the overlay adds but the base lacks still appears.
        var h1 = lex.Find("H1");
        Assert.NotNull(h1);
        Assert.Equal("отец", h1!.Expl);
        // Untouched entries stay purely English.
        Assert.Equal("father of worship", lex.Find("H29")!.Expl);
    }

    [Fact]
    public void Classic_without_overlay_is_plain_english()
    {
        var lex = new ClassicStrongLexicon(EnJson, null);
        Assert.False(lex.HasRussian);
        Assert.Equal("something said", lex.Find("G3056")!.Expl);
        Assert.Null(lex.Find("H1"));
    }

    [Fact]
    public void Classic_empty_object_overlay_is_not_russian_like_lexicon_dart()
    {
        // lexicon.dart: lexiconHasRussian = ru != null && ru.isNotEmpty — a valid empty «{}»
        // parses fine but merges nothing, so the attribution stays English.
        var lex = new ClassicStrongLexicon(EnJson, "{}");
        Assert.False(lex.HasRussian);
        Assert.Equal("something said", lex.Find("G3056")!.Expl);
        Assert.Null(lex.Find("H1"));
    }

    [Fact]
    public void Classic_corrupt_overlay_json_stays_english_like_the_oracle()
    {
        // lexicon_ru_io catches every overlay read/parse error and keeps the English dictionary.
        foreach (var corrupt in new[]
        {
            "{\"G3056\": {\"lemma\":",          // truncated mid-string
            "not json at all",                      // invalid JSON
            "[1,2,3]",                              // valid JSON, wrong shape
            "",                                     // empty file content
        })
        {
            var lex = new ClassicStrongLexicon(EnJson, corrupt);
            Assert.False(lex.HasRussian);
            Assert.True(lex.Count > 0);
            Assert.Equal("something said", lex.Find("G3056")!.Expl);
        }
    }

    [Fact]
    public void CreateDefault_missing_or_corrupt_overlay_file_never_throws()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sb-strongs-n1-" + Guid.NewGuid().ToString("N"));
        try
        {
            // No dictionaries directory at all: plain English.
            var lex = ClassicStrongLexicon.CreateDefault(dir);
            Assert.False(lex.HasRussian);
            Assert.NotNull(lex.Find("G3056"));

            // A corrupt overlay file on disk: still English, no exception anywhere.
            Directory.CreateDirectory(Path.Combine(dir, "dictionaries"));
            File.WriteAllText(Path.Combine(dir, "dictionaries", "strongs_ru.json"), "{\"G3056\": {\"lemma\": \"λόγος\"");
            lex = ClassicStrongLexicon.CreateDefault(dir);
            Assert.False(lex.HasRussian);
            Assert.True(lex.Count > 1000); // embedded English base intact
            Assert.NotNull(lex.Find("G3056"));

            // An empty overlay file: same tolerance.
            File.WriteAllText(Path.Combine(dir, "dictionaries", "strongs_ru.json"), "");
            lex = ClassicStrongLexicon.CreateDefault(dir);
            Assert.False(lex.HasRussian);
            Assert.NotNull(lex.Find("G3056"));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void Card_fallback_strips_one_trailing_letter()
    {
        var lex = new ClassicStrongLexicon(EnJson, null);
        Assert.NotNull(lex.FindCardArticle("G3056"));
        // A dStrong variant falls back to its base article exactly like the oracle card.
        Assert.Equal("father of worship", lex.FindCardArticle("H29G")!.Expl);
        Assert.Null(lex.FindCardArticle("G9999"));
        // Stripping is one letter only and only ASCII uppercase.
        Assert.Null(lex.FindCardArticle("G305"));
    }

    [Fact]
    public void Card_fallback_unpads_after_the_letter_strip()
    {
        var lex = new ClassicStrongLexicon(EnJson, null);
        // OQ 124 (owner 2026-12-22): a padded dStrong reaches the unpadded classical key.
        Assert.Equal("father of worship", lex.FindCardArticle("H0029G")!.Expl);
        Assert.Equal("father of worship", lex.FindCardArticle("H29G")!.Expl);
        Assert.Equal("father of worship", lex.FindCardArticle("h29g")!.Expl);
        // A padded code without a letter unpads too.
        Assert.Equal("father of worship", lex.FindCardArticle("H0029")!.Expl);
        // No unpadded article → still null; unpadded exact keys are untouched.
        Assert.Null(lex.FindCardArticle("H9999G"));
        Assert.NotNull(lex.FindCardArticle("H29"));
    }

    [Fact]
    public void PadStrong4_matrix()
    {
        Assert.Equal("H0430", StrongStepLexicon.PadStrong4("H430"));
        Assert.Equal("H0029G", StrongStepLexicon.PadStrong4("H29G"));
        Assert.Equal("G3056", StrongStepLexicon.PadStrong4("G3056"));
        Assert.Null(StrongStepLexicon.PadStrong4("X1"));
        Assert.Null(StrongStepLexicon.PadStrong4("H"));
        Assert.Null(StrongStepLexicon.PadStrong4("H12345"));
    }

    [Fact]
    public void Embedded_english_base_loads()
    {
        // The embedded resource is build-time linked from the oracle asset — no data dir needed.
        var lex = new ClassicStrongLexicon(StrongDictionaryAsset.EnglishJson(), null);
        Assert.Equal(14298, lex.Count);
        var g = lex.Find("G3056");
        Assert.NotNull(g);
        Assert.Equal("lógos", g!.Xlit);
        Assert.StartsWith("something said", g.Expl);
    }

    [Fact]
    public void Real_data_ru_overlay_matches_oracle_merge()
    {
        var data = AwAuiTestData.RequireDataDirectory();
        if (!File.Exists(Path.Combine(data, "dictionaries", "strongs_ru.json")))
        {
            throw new Xunit.Sdk.XunitException(AwAuiTestData.MissingMessage + " (dictionaries/strongs_ru.json)");
        }
        var lex = ClassicStrongLexicon.CreateDefault(data);
        Assert.True(lex.HasRussian);
        var g = lex.Find("G3056")!;
        // Golden of oracle-golden.json: ru expl, greek lemma, english kjv fallback.
        Assert.Equal("Слово, выражение, изречение, дело, речь, рассказ, молва, слух.", g.Expl);
        Assert.Equal("λόγος", g.Lemma);
        Assert.StartsWith(":--account", g.Kjv);
        var h = lex.Find("H430")!;
        Assert.Equal("אֱלֹהִים", h.Lemma);
        Assert.Equal("n-m", h.Pos);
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

    [Fact]
    public void Step_lexicon_lookup_chain_matches_oracle()
    {
        var path = AwAuiTestData.Require(StepModule("strongs-step"), "strongs-step module");
        using var reader = ModuleReader.Open(path);
        var lex = new StrongStepLexicon(reader);

        // Exact key: G3056 resolves directly, 14 definition rows, no LXX for a Greek base.
        var g = lex.Entries("G3056");
        Assert.Single(g);
        Assert.Equal("G3056", g[0].Key);
        Assert.Equal("λόγος", g[0].Lemma);
        Assert.Equal("word", g[0].Gloss);
        Assert.Equal(14, g[0].Defs.Count);
        Assert.Empty(g[0].Lxx);
        Assert.Equal("G3056", g[0].Base);

        // lex_base chain: H430 has no exact/pad4 row — the first key of the base is H0430G.
        var h = lex.Entries("H430");
        Assert.Single(h);
        Assert.Equal("H0430G", h[0].Key);
        Assert.Equal("H430", h[0].Base);
        Assert.Equal("אֱלֹהִים", h[0].Lemma);
        Assert.Equal(12, h[0].Defs.Count);
        Assert.Equal("bdb-full", h[0].Defs[^1].Source);

        // LXX equivalents of the Hebrew base, oracle order ((src & 6) DESC, n DESC).
        Assert.Equal(12, h[0].Lxx.Count);
        Assert.Equal("G2316", h[0].Lxx[0].Greek);
        Assert.Equal(1988, h[0].Lxx[0].Count);
        Assert.Equal("θεός", h[0].Lxx[0].Lemma);
        Assert.Equal("G2962", h[0].Lxx[1].Greek);
        Assert.Equal("κύριος", h[0].Lxx[1].Lemma);

        // A dStrong key resolves directly; the multi-number list yields one entry per code.
        Assert.Equal("H0430G", lex.Entries("H0430G")[0].Key);
        Assert.Equal(2, lex.Entries("H430 G3056").Count);
        Assert.Empty(lex.Entries("H9999"));
    }

    [Fact]
    public void Step_lexicon_ru_carries_russian_glosses()
    {
        var path = AwAuiTestData.Require(StepModule("strongs-step-ru"), "strongs-step-ru module");
        using var reader = ModuleReader.Open(path);
        var lex = new StrongStepLexicon(reader);
        var g = lex.Entries("G3056");
        Assert.Single(g);
        Assert.Equal("слово, выражение, изречение; слова", g[0].Gloss);
        // The Russian module keeps the LXX table additive like the English one.
        var h = lex.Entries("H430");
        Assert.Equal(12, h[0].Lxx.Count);
    }

    [Fact]
    public void Step_lexicon_morph_expansion()
    {
        var path = AwAuiTestData.Require(StepModule("strongs-step"), "strongs-step module");
        using var reader = ModuleReader.Open(path);
        var lex = new StrongStepLexicon(reader);
        var morph = lex.Morph("N-NSM MISSING-CODE");
        Assert.Single(morph);
        Assert.Equal("N-NSM", morph[0].Code);
        Assert.Equal("Noun Nominative Singular Masculine", morph[0].Short);
        Assert.Contains("Case=Nominative", morph[0].Long);
    }

    [Fact]
    public void Service_picks_lexicon_by_language_like_the_oracle()
    {
        var data = AwAuiTestData.RequireDataDirectory();
        var step = AwAuiTestData.Require(StepModule("strongs-step"), "strongs-step module");
        var stepRu = AwAuiTestData.Require(StepModule("strongs-step-ru"), "strongs-step-ru module");
        using var service = new StrongDictionaryService(data, step, stepRu);
        // find_lex_module: non-English UI reads the Russian module, English the base one.
        Assert.Equal("word", service.LexEntries("G3056", "en")[0].Gloss);
        Assert.Equal("слово, выражение, изречение; слова", service.LexEntries("G3056", "ru")[0].Gloss);
        // The classic card article is language-independent (overlay already merged).
        var article = service.FindCardArticle("G3056 H1254");
        Assert.NotNull(article);
        Assert.Equal("G3056", article!.Key);
        Assert.Null(service.FindCardArticle("not-a-strong"));
    }

    [Fact]
    public void Service_without_step_modules_answers_empty()
    {
        using var service = new StrongDictionaryService(null, null, null);
        Assert.Empty(service.LexEntries("G3056", "en"));
        Assert.Empty(service.Morph("N-NSM", "en"));
        // The classic embedded dictionary still answers.
        Assert.NotNull(service.FindCardArticle("G3056"));
    }

    [Fact]
    public void Service_broken_ru_module_stays_empty_never_falls_back_to_english()
    {
        // find_lex_module picks the existing strongs-step-ru file for a non-English UI and
        // open_cached fails on it forever: the answer is empty on every call, never the
        // English lexicon — the two languages are never mixed into one answer.
        var step = AwAuiTestData.Require(StepModule("strongs-step"), "strongs-step module");
        var dir = Path.Combine(Path.GetTempPath(), "sb-strongs-r2-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var broken = Path.Combine(dir, "strongs-step-ru.sbz");
            File.WriteAllText(broken, "this is not a module archive, just garbage bytes");
            using var service = new StrongDictionaryService(null, step, broken);
            // First call: open fails inside. Second call: the broken file must NOT be
            // forgotten — before the fix the path was nulled and English entries leaked in.
            Assert.Empty(service.LexEntries("G3056", "ru"));
            Assert.Empty(service.LexEntries("G3056", "ru"));
            Assert.Empty(service.LexEntries("H430", "ru"));
            // English UI still reads the intact English module — the pick is per language.
            Assert.Equal("word", service.LexEntries("G3056", "en")[0].Gloss);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void Service_broken_en_module_stays_empty_never_falls_back_to_russian()
    {
        // Mirror of the broken-ru rule: strongs-step exists but fails to open — the oracle's
        // open_cached fails on every call and the answer is empty, never the Russian entries.
        var stepRu = AwAuiTestData.Require(StepModule("strongs-step-ru"), "strongs-step-ru module");
        var dir = Path.Combine(Path.GetTempPath(), "sb-strongs-r4-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var broken = Path.Combine(dir, "strongs-step.sbz");
            File.WriteAllText(broken, "this is not a module archive, just garbage bytes");
            using var service = new StrongDictionaryService(null, broken, stepRu);
            // First and second call alike: the installed-but-broken file must not fall back
            // to the Russian lexicon — before the fix the second path leaked Russian entries.
            Assert.Empty(service.LexEntries("G3056", "en"));
            Assert.Empty(service.LexEntries("G3056", "en"));
            Assert.Empty(service.LexEntries("H430", "en"));
            // Russian UI still reads the intact Russian module — the pick is per language.
            Assert.Equal("слово, выражение, изречение; слова", service.LexEntries("G3056", "ru")[0].Gloss);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void Service_en_module_absent_falls_back_to_russian_like_the_oracle()
    {
        // The oracle's or_else: when the file of the UI language does not exist at all
        // (module not installed), the other language's file is picked instead.
        var stepRu = AwAuiTestData.Require(StepModule("strongs-step-ru"), "strongs-step-ru module");
        var missing = Path.Combine(Path.GetTempPath(), "sb-strongs-no-such-" + Guid.NewGuid().ToString("N"), "strongs-step.sbz");
        using var service = new StrongDictionaryService(null, missing, stepRu);
        Assert.Equal("слово, выражение, изречение; слова", service.LexEntries("G3056", "en")[0].Gloss);
        // Null path is the same «not installed» case.
        using var service2 = new StrongDictionaryService(null, null, stepRu);
        Assert.Equal("слово, выражение, изречение; слова", service2.LexEntries("G3056", "en")[0].Gloss);
    }
}
