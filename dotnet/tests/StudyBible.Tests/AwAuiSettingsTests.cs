using System;
using System.IO;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Typed reader settings over UserData.Meta*: defaults, lenient parse with rollback of broken
/// values (boundaries of moduleCacheMb included), canonical round-trip through a real
/// userdata.db, preserved unknown keys and order-independent updates. The reading font,
/// the interlinear switch and the parallel module (OQ 96, 97, 109) are pinned here too.
/// </summary>
public class AwAuiSettingsTests
{
    private static string NewUserDataPath()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "sbm2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "userdata.db");
    }

    [Fact]
    public void Missing_document_yields_defaults()
    {
        var settings = ReaderSettingsStore.Parse(null);
        Assert.Equal(UiTheme.System, settings.Theme);
        Assert.Equal(1.0, settings.FontScale);
        Assert.Equal(ReaderMode.Reading, settings.ReaderMode);
        Assert.Equal(ReaderLayerSet.Default, settings.Layers);
        Assert.Equal(string.Empty, settings.XrefModule);
        Assert.Equal(string.Empty, settings.InterlinearModule);
        Assert.Equal("Literata", settings.ReadingFont);
        Assert.False(settings.Interlinear);
        Assert.Equal(string.Empty, settings.CompareModule);
        Assert.Equal(400, settings.ModuleCacheMb);
        Assert.Equal(ReadingPosition.Default, settings.Position);
        Assert.Equal(UiLanguage.Ru, settings.Language);
        Assert.Equal(400L * 1024 * 1024, settings.ModuleCacheBytes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("{\"theme\":")]
    public void Broken_document_rolls_back_to_defaults(string raw)
    {
        Assert.Equal(ReaderSettings.Default, ReaderSettingsStore.Parse(raw));
    }

    [Fact]
    public void Round_trip_through_userdata_db()
    {
        var path = NewUserDataPath();
        var expected = new ReaderSettings
        {
            Theme = UiTheme.Dark,
            FontScale = 1.75,
            ReaderMode = ReaderMode.Study,
            Layers = new ReaderLayerSet(Xrefs: true, Compare: true, Footnotes: false, Strongs: false),
            ReadingFont = "Gentium Book Plus",
            XrefModule = "openbible-xrefs",
            InterlinearModule = "oshb",
            Interlinear = true,
            CompareModule = "engbsb",
            ModuleCacheMb = 256,
            Position = new ReadingPosition("engbsb", "JHN", 3, 16),
            Language = UiLanguage.En,
        };
        using (var userData = UserData.Open(path))
        {
            var store = new ReaderSettingsStore(userData);
            Assert.Null(userData.MetaGet(ReaderSettings.MetaKey));
            Assert.Equal(ReaderSettings.Default, store.Load());
            store.Save(expected);
            Assert.Equal(expected, store.Load());
        }
        using (var userData = UserData.Open(path))
        {
            Assert.Equal(expected, new ReaderSettingsStore(userData).Load());
        }
    }

    [Fact]
    public void Save_normalizes_and_load_returns_stored_values()
    {
        var path = NewUserDataPath();
        using var userData = UserData.Open(path);
        var store = new ReaderSettingsStore(userData);
        store.Save(new ReaderSettings
        {
            Theme = UiTheme.Light,
            FontScale = 99.0,
            ModuleCacheMb = 99,
            Position = new ReadingPosition("russyn", "ZZZZ", 0, 0),
        });
        var loaded = store.Load();
        Assert.Equal(UiTheme.Light, loaded.Theme);
        Assert.Equal(1.0, loaded.FontScale);
        Assert.Equal(400, loaded.ModuleCacheMb);
        Assert.Equal(new ReadingPosition("russyn", "GEN", 1, 1), loaded.Position);
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(2000, 2000)]
    [InlineData(99, 400)]
    [InlineData(2001, 400)]
    [InlineData(0, 400)]
    [InlineData(-1, 400)]
    [InlineData(400, 400)]
    [InlineData(int.MaxValue, 400)]
    public void Module_cache_boundaries(int stored, int expected)
    {
        var json = "{\"moduleCacheMb\":" + stored.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        var parsed = ReaderSettingsStore.Parse(json);
        Assert.Equal(expected, parsed.ModuleCacheMb);
        Assert.Equal((long)expected * 1024L * 1024L, parsed.ModuleCacheBytes);
        Assert.Equal(expected, (new ReaderSettings { ModuleCacheMb = stored }).Normalized().ModuleCacheMb);
    }

    [Theory]
    [InlineData("\"abc\"")]
    [InlineData("1200.5")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("[256]")]
    public void Broken_module_cache_value_rolls_back_to_default(string rawValue)
    {
        var parsed = ReaderSettingsStore.Parse("{\"moduleCacheMb\":" + rawValue + "}");
        Assert.Equal(ReaderSettings.DefaultModuleCacheMb, parsed.ModuleCacheMb);
    }

    [Fact]
    public void Broken_fields_roll_back_to_defaults_individually()
    {
        const string json = "{" +
            "\"theme\":\"blue\"," +
            "\"fontScale\":\"big\"," +
            "\"readerMode\":\"scroll\"," +
            "\"layers\":{\"xrefs\":\"yes\",\"compare\":true,\"footnotes\":1,\"strongs\":false}," +
            "\"readingFont\":\"Comic Sans MS\"," +
            "\"xrefModule\":42," +
            "\"interlinearModule\":7," +
            "\"interlinear\":\"yes\"," +
            "\"compareModule\":9," +
            "\"moduleCacheMb\":2001," +
            "\"position\":{\"module\":null,\"book\":\"ZZZZZ\",\"chapter\":0,\"verse\":-3}," +
            "\"uiLang\":\"de\"" +
            "}";
        var parsed = ReaderSettingsStore.Parse(json);
        Assert.Equal(UiTheme.System, parsed.Theme);
        Assert.Equal(1.0, parsed.FontScale);
        Assert.Equal(ReaderMode.Reading, parsed.ReaderMode);
        Assert.True(parsed.Layers.Xrefs);
        Assert.True(parsed.Layers.Compare);
        Assert.Equal(ReaderLayerSet.Default.Footnotes, parsed.Layers.Footnotes);
        Assert.False(parsed.Layers.Strongs);
        Assert.Equal(string.Empty, parsed.XrefModule);
        Assert.Equal(string.Empty, parsed.InterlinearModule);
        Assert.Equal("Literata", parsed.ReadingFont);
        Assert.False(parsed.Interlinear);
        Assert.Equal(string.Empty, parsed.CompareModule);
        Assert.Equal(400, parsed.ModuleCacheMb);
        Assert.Equal(ReadingPosition.Default, parsed.Position);
        Assert.Equal(UiLanguage.Ru, parsed.Language);
    }

    [Fact]
    public void Valid_values_of_every_field_survive_a_parse()
    {
        var settings = ReaderSettingsStore.Parse(
            "{\"theme\":\"Light\",\"fontScale\":2.5,\"readerMode\":\"STUDY\"," +
            "\"layers\":{\"xrefs\":false,\"compare\":true,\"footnotes\":false,\"strongs\":true}," +
            "\"readingFont\":\" gentium book plus \",\"interlinear\":true," +
            "\"xrefModule\":\"  os-xrefs \",\"interlinearModule\":\" oshb \"," +
            "\"compareModule\":\" engbsb \",\"moduleCacheMb\":100," +
            "\"position\":{\"module\":\"russyn\",\"book\":\"JHN\",\"chapter\":3,\"verse\":16}," +
            "\"uiLang\":\"en\"}");
        Assert.Equal(UiTheme.Light, settings.Theme);
        Assert.Equal(2.5, settings.FontScale);
        Assert.Equal(ReaderMode.Study, settings.ReaderMode);
        Assert.Equal(new ReaderLayerSet(false, true, false, true), settings.Layers);
        Assert.Equal("Gentium Book Plus", settings.ReadingFont);
        Assert.True(settings.Interlinear);
        Assert.Equal("os-xrefs", settings.XrefModule);
        Assert.Equal("oshb", settings.InterlinearModule);
        Assert.Equal("engbsb", settings.CompareModule);
        Assert.Equal(100, settings.ModuleCacheMb);
        Assert.Equal(new ReadingPosition("russyn", "JHN", 3, 16), settings.Position);
        Assert.Equal(UiLanguage.En, settings.Language);
    }

    [Fact]
    public void Serialization_is_canonical_regardless_of_key_order()
    {
        var a = ReaderSettingsStore.Parse("{\"theme\":\"dark\",\"fontScale\":1.5,\"uiLang\":\"en\"}");
        var b = ReaderSettingsStore.Parse("{\"uiLang\":\"en\",\"fontScale\":1.5,\"theme\":\"dark\"}");
        Assert.Equal(a, b);
        var expected = new ReaderSettings { Theme = UiTheme.Dark, FontScale = 1.5, Language = UiLanguage.En };
        Assert.Equal(ReaderSettingsStore.Serialize(expected), ReaderSettingsStore.Serialize(a));
        Assert.Equal(ReaderSettingsStore.Serialize(expected), ReaderSettingsStore.Serialize(b));
        Assert.Equal(expected, ReaderSettingsStore.Parse(ReaderSettingsStore.Serialize(expected)));
    }

    [Fact]
    public void Independent_updates_commute()
    {
        var path = NewUserDataPath();
        using var userData = UserData.Open(path);
        var store = new ReaderSettingsStore(userData);
        store.Update(s => s with { Theme = UiTheme.Dark });
        var themeThenScale = store.Update(s => s with { FontScale = 1.4 });

        var other = Path.Combine(Path.GetDirectoryName(path)!, "other.db");
        using var otherUserData = UserData.Open(other);
        var otherStore = new ReaderSettingsStore(otherUserData);
        otherStore.Update(s => s with { FontScale = 1.4 });
        var scaleThenTheme = otherStore.Update(s => s with { Theme = UiTheme.Dark });

        Assert.Equal(themeThenScale, scaleThenTheme);
        Assert.Equal(1.4, store.Load().FontScale);
        Assert.Equal(UiTheme.Dark, store.Load().Theme);
    }

    [Fact]
    public void Serialization_pins_the_canonical_document()
    {
        // Every key of the stored document in its canonical order: a schema change has to
        // update this string, KnownKeys and the parser together.
        Assert.Equal(
            "{\"version\":1,\"theme\":\"system\",\"fontScale\":1,\"readingFont\":\"Literata\"," +
            "\"readerMode\":\"reading\"," +
            "\"layers\":{\"xrefs\":true,\"compare\":false,\"footnotes\":true,\"strongs\":true}," +
            "\"xrefModule\":\"\",\"interlinearModule\":\"\",\"interlinear\":false," +
            "\"compareModule\":\"\",\"studyPaneRatio\":0.5,\"moduleCacheMb\":400," +
            "\"position\":{\"module\":\"\",\"book\":\"GEN\",\"chapter\":1,\"verse\":1}," +
            "\"uiLang\":\"ru\",\"activePlan\":\"\",\"planStart\":\"\"," +
            "\"voiceEngine\":\"auto\",\"voiceRate\":1}",
            ReaderSettingsStore.Serialize(ReaderSettings.Default));
    }

    [Theory]
    [InlineData("auto", 1.0, "auto", 1.0)]
    [InlineData("system", 0.6, "system", 0.6)]
    [InlineData("system", 1.6, "system", 1.6)]
    [InlineData("SYSTEM", 1.0, "system", 1.0)]
    [InlineData("neural", 0.8, "auto", 0.8)]
    [InlineData("", 1.0, "auto", 1.0)]
    [InlineData(null, 1.0, "auto", 1.0)]
    [InlineData("auto", 0.2, "auto", 0.6)]
    [InlineData("auto", 5.0, "auto", 1.6)]
    [InlineData("auto", double.NaN, "auto", 1.0)]
    public void Read_aloud_engine_and_rate_follow_the_oracle_values_and_roll_back_when_invalid(
        string? engine, double rate, string expectedEngine, double expectedRate)
    {
        string json = "{\"voiceEngine\":" + System.Text.Json.JsonSerializer.Serialize(engine)
            + ",\"voiceRate\":" + rate.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "}";
        var parsed = ReaderSettingsStore.Parse(json);
        Assert.Equal(expectedEngine, parsed.VoiceEngine);
        Assert.Equal(expectedRate, parsed.VoiceRate, 2);

        var normalized = new ReaderSettings { VoiceEngine = engine!, VoiceRate = rate }.Normalized();
        Assert.Equal(expectedEngine, normalized.VoiceEngine);
        Assert.Equal(expectedRate, normalized.VoiceRate, 2);

        var roundTrip = ReaderSettingsStore.Parse(ReaderSettingsStore.Serialize(parsed));
        Assert.Equal(parsed.VoiceEngine, roundTrip.VoiceEngine);
        Assert.Equal(parsed.VoiceRate, roundTrip.VoiceRate, 2);
    }

    [Fact]
    public void Read_aloud_keys_keep_the_oracle_order_after_the_existing_ones()
    {
        string json = ReaderSettingsStore.Serialize(ReaderSettings.Default with { VoiceEngine = "system", VoiceRate = 1.25 });
        int planStart = json.IndexOf("\"planStart\"", StringComparison.Ordinal);
        int engine = json.IndexOf("\"voiceEngine\":\"system\"", StringComparison.Ordinal);
        int rate = json.IndexOf("\"voiceRate\":1.25", StringComparison.Ordinal);
        Assert.True(planStart >= 0 && engine > planStart && rate > engine);
        Assert.EndsWith("}", json);
    }

    [Theory]
    [InlineData("Literata", "Literata")]
    [InlineData("  literata ", "Literata")]
    [InlineData("Gentium Book Plus", "Gentium Book Plus")]
    [InlineData("gentium book plus", "Gentium Book Plus")]
    [InlineData("GentiumBookPlus-Regular.ttf", "Literata")]
    [InlineData("Noto Serif Hebrew", "Literata")]
    [InlineData("", "Literata")]
    [InlineData(null, "Literata")]
    public void Reading_font_is_validated_against_the_registered_families(string? stored, string expected)
    {
        string json = "{\"readingFont\":" + System.Text.Json.JsonSerializer.Serialize(stored) + "}";
        Assert.Equal(expected, ReaderSettingsStore.Parse(json).ReadingFont);
        Assert.Equal(expected, (new ReaderSettings { ReadingFont = stored! }).Normalized().ReadingFont);
    }

    [Fact]
    public void Reading_fonts_are_the_text_families_of_the_embedded_faces()
    {
        Assert.Equal(new[] { "Literata", "Gentium Book Plus" }, ReaderSettings.ReadingFonts);
    }

    [Fact]
    public void Unknown_top_level_keys_of_a_newer_build_survive_a_save()
    {
        var path = NewUserDataPath();
        using var userData = UserData.Open(path);
        userData.MetaSet(ReaderSettings.MetaKey,
            "{\"theme\":\"dark\",\"futureFeature\":{\"nested\":[1,2]},\"another\":\"keep\"}");
        var store = new ReaderSettingsStore(userData);
        var loaded = store.Load();
        Assert.Equal(UiTheme.Dark, loaded.Theme);
        store.Save(loaded with { FontScale = 1.2 });
        var raw = userData.MetaGet(ReaderSettings.MetaKey);
        Assert.NotNull(raw);
        Assert.Contains("\"futureFeature\":{\"nested\":[1,2]}", raw);
        Assert.Contains("\"another\":\"keep\"", raw);
        Assert.Equal(1.2, store.Load().FontScale);
        Assert.Equal(UiTheme.Dark, store.Load().Theme);
    }

    [Fact]
    public void Update_persists_the_change()
    {
        var path = NewUserDataPath();
        using var userData = UserData.Open(path);
        var store = new ReaderSettingsStore(userData);
        var next = store.Update(s => s with { ReaderMode = ReaderMode.Study, Position = new ReadingPosition("russyn", "MAT", 5, 3) });
        Assert.Equal(ReaderMode.Study, next.ReaderMode);
        Assert.Equal(new ReadingPosition("russyn", "MAT", 5, 3), next.Position);
        Assert.Equal(next, store.Load());
    }

    [Fact]
    public void Normalized_rejects_unknown_enum_values()
    {
        var normalized = new ReaderSettings
        {
            Theme = (UiTheme)99,
            ReaderMode = (ReaderMode)7,
            Language = (UiLanguage)5,
            FontScale = double.NaN,
        }.Normalized();
        Assert.Equal(ReaderSettings.Default, normalized);
    }
}
