using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>Colour theme of the reader (light/dark/system).</summary>
public enum UiTheme
{
    Light,
    Dark,
    System,
}

/// <summary>Reader pane mode: plain reading flow or the study layout with layers.</summary>
public enum ReaderMode
{
    Reading,
    Study,
}

/// <summary>UI language of the reader shell.</summary>
public enum UiLanguage
{
    Ru,
    En,
}

/// <summary>Where the reader was last left: module, book, chapter, verse.</summary>
public sealed record ReadingPosition(string Module, string Book, int Chapter, int Verse)
{
    public static ReadingPosition Default { get; } = new(string.Empty, "GEN", 1, 1);

    /// <summary>Replace every broken field with the default one (never throws).</summary>
    public ReadingPosition Normalized()
    {
        var module = Module?.Trim() ?? string.Empty;
        var book = BookCode.TryCreate(Book?.Trim(), out var valid) ? valid.AsString() : Default.Book;
        var chapter = Chapter is >= 1 and <= 300 ? Chapter : Default.Chapter;
        var verse = Verse is >= 1 and <= 300 ? Verse : Default.Verse;
        return new ReadingPosition(module, book, chapter, verse);
    }

    public override string ToString() => Module + "/" + Book + " " + Chapter + ":" + Verse;
}

/// <summary>Enabled reading-pane layers: xrefs, parallel compare, footnotes, strong's.</summary>
public sealed record ReaderLayerSet(bool Xrefs, bool Compare, bool Footnotes, bool Strongs)
{
    public static ReaderLayerSet Default { get; } = new(true, false, true, true);
}

/// <summary>
/// Typed reader settings (Stage 3 M2). One owner of the meta('ui_settings') JSON document:
/// screens read and write this type through <see cref="ReaderSettingsStore"/> and never
/// touch UserData or raw keys. Every field has a default; a broken or incompatible stored
/// value rolls back to that default instead of throwing.
/// </summary>
public sealed record ReaderSettings
{
    public const string MetaKey = "ui_settings";
    public const int SchemaVersion = 1;

    public const int MinModuleCacheMb = 100;
    public const int MaxModuleCacheMb = 2000;
    public const int DefaultModuleCacheMb = 400;

    public const double MinFontScale = 0.5;
    public const double MaxFontScale = 3.0;
    public const double DefaultFontScale = 1.0;

    public const double MinStudyPaneRatio = 0.25;
    public const double MaxStudyPaneRatio = 0.75;
    public const double DefaultStudyPaneRatio = 0.5;

    /// <summary>Family of the verse text when the reader has not picked another one.</summary>
    public const string DefaultReadingFont = "Literata";

    /// <summary>
    /// Families the verse text can be set to (OQ 96): the embedded faces whose glyphs cover
    /// the translation text. Noto Serif Hebrew stays out — it is the Hebrew face of the
    /// interlinear, not a text face of a Russian or English verse.
    /// </summary>
    public static IReadOnlyList<string> ReadingFonts { get; } =
        new[] { DefaultReadingFont, "Gentium Book Plus" };

    public UiTheme Theme { get; init; } = UiTheme.System;
    public double FontScale { get; init; } = DefaultFontScale;
    /// <summary>Family of the verse text; one of <see cref="ReadingFonts"/> (OQ 96).</summary>
    public string ReadingFont { get; init; } = DefaultReadingFont;
    public ReaderMode ReaderMode { get; init; } = ReaderMode.Reading;
    public ReaderLayerSet Layers { get; init; } = ReaderLayerSet.Default;
    public string XrefModule { get; init; } = string.Empty;
    /// <summary>Original-text module the interlinear reads from; empty — the automatic probe (OQ 102).</summary>
    public string InterlinearModule { get; init; } = string.Empty;
    /// <summary>Interlinear switch of the reading chrome (OQ 109).</summary>
    public bool Interlinear { get; init; }
    /// <summary>Parallel translation of the Study panel; empty — the first candidate (OQ 97).</summary>
    public string CompareModule { get; init; } = string.Empty;
    /// <summary>Share of the reading split the Study pane takes on a wide window (OQ 98).</summary>
    public double StudyPaneRatio { get; init; } = DefaultStudyPaneRatio;
    public int ModuleCacheMb { get; init; } = DefaultModuleCacheMb;
    public ReadingPosition Position { get; init; } = ReadingPosition.Default;
    public UiLanguage Language { get; init; } = UiLanguage.Ru;
    /// <summary>Id of the active reading plan of plans.json; empty — no plan (OQ 94).</summary>
    public string ActivePlan { get; init; } = string.Empty;
    /// <summary>Start date of the active plan, strict yyyy-mm-dd; empty — the plan has not started.</summary>
    public string PlanStart { get; init; } = string.Empty;
    /// <summary>Read-aloud engine of the Flutter reader (state.dart voiceEngine): "auto" or
    /// "system" — every other stored value rolls back to "auto".</summary>
    public string VoiceEngine { get; init; } = VoiceEngineAuto;
    /// <summary>Read-aloud speed multiplier 0.6–1.6 (state.dart voiceRate).</summary>
    public double VoiceRate { get; init; } = TtsVoiceDefaults.Rate;

    public const string VoiceEngineAuto = "auto";
    public const string VoiceEngineSystem = "system";

    public static ReaderSettings Default { get; } = new();

    /// <summary>Disk budget handed to the module cache (ModuleCache.EnsureUnpacked/Evict).</summary>
    public long ModuleCacheBytes => (long)ModuleCacheMb * 1024L * 1024L;

    /// <summary>
    /// Hold a requested font scale inside [MinFontScale, MaxFontScale]; a non-finite value
    /// yields the default. The settings UI steps through this so a button at the bound stays
    /// at the bound instead of handing ~Normalized a value it would roll back to the default.
    /// </summary>
    public static double ClampFontScale(double scale) =>
        double.IsFinite(scale) ? Math.Clamp(scale, MinFontScale, MaxFontScale) : DefaultFontScale;

    /// <summary>The known reading family matching <paramref name="family"/>, else the default.</summary>
    public static string NormalizeReadingFont(string? family)
    {
        var trimmed = family?.Trim();
        foreach (string known in ReadingFonts)
        {
            if (string.Equals(known, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }
        return DefaultReadingFont;
    }

    /// <summary>Step a font scale, rounded to two decimals and clamped to the range.</summary>
    public static double StepFontScale(double scale, double step) =>
        ClampFontScale(Math.Round(ClampFontScale(scale) + step, 2));

    /// <summary>
    /// Hold a requested Study pane share inside [MinStudyPaneRatio, MaxStudyPaneRatio]; a
    /// non-finite value yields the default. The divider drag goes through this so a drag to the
    /// edge stays on the edge instead of handing ~Normalized a value it would roll back.
    /// </summary>
    public static double ClampStudyPaneRatio(double ratio) =>
        double.IsFinite(ratio)
            ? Math.Round(Math.Clamp(ratio, MinStudyPaneRatio, MaxStudyPaneRatio), 3, MidpointRounding.AwayFromZero)
            : DefaultStudyPaneRatio;

    /// <summary>Hold a requested cache budget inside [MinModuleCacheMb, MaxModuleCacheMb].</summary>
    public static int ClampModuleCacheMb(int megabytes) =>
        Math.Clamp(megabytes, MinModuleCacheMb, MaxModuleCacheMb);

    /// <summary>The known read-aloud engine matching <paramref name="engine"/>, else "auto"
    /// (the Flutter reader shows a stored "neural" as "auto": sherpa_onnx is cut).</summary>
    public static string NormalizeVoiceEngine(string? engine) =>
        string.Equals(engine?.Trim(), VoiceEngineSystem, StringComparison.OrdinalIgnoreCase)
            ? VoiceEngineSystem
            : VoiceEngineAuto;

    /// <summary>Hold a requested read-aloud rate inside [MinRate, MaxRate]; a non-finite value
    /// yields the default, rounded to two decimals like the stored value.</summary>
    public static double ClampVoiceRate(double rate) =>
        double.IsFinite(rate)
            ? Math.Round(Math.Clamp(rate, TtsVoiceDefaults.MinRate, TtsVoiceDefaults.MaxRate), 2)
            : TtsVoiceDefaults.Rate;

    /// <summary>Replace every out-of-range or broken field with its default (never throws).</summary>
    public ReaderSettings Normalized()
    {
        var fontScale = double.IsFinite(FontScale) && FontScale >= MinFontScale && FontScale <= MaxFontScale
            ? FontScale
            : DefaultFontScale;
        var paneRatio = double.IsFinite(StudyPaneRatio)
            && StudyPaneRatio >= MinStudyPaneRatio && StudyPaneRatio <= MaxStudyPaneRatio
            ? Math.Round(StudyPaneRatio, 3, MidpointRounding.AwayFromZero)
            : DefaultStudyPaneRatio;
        var cacheMb = ModuleCacheMb >= MinModuleCacheMb && ModuleCacheMb <= MaxModuleCacheMb
            ? ModuleCacheMb
            : DefaultModuleCacheMb;
        return this with
        {
            Theme = Enum.IsDefined(Theme) ? Theme : UiTheme.System,
            FontScale = fontScale,
            ReaderMode = Enum.IsDefined(ReaderMode) ? ReaderMode : ReaderMode.Reading,
            ReadingFont = NormalizeReadingFont(ReadingFont),
            Layers = Layers ?? ReaderLayerSet.Default,
            XrefModule = XrefModule?.Trim() ?? string.Empty,
            InterlinearModule = InterlinearModule?.Trim() ?? string.Empty,
            CompareModule = CompareModule?.Trim() ?? string.Empty,
            StudyPaneRatio = paneRatio,
            ModuleCacheMb = cacheMb,
            Position = (Position ?? ReadingPosition.Default).Normalized(),
            Language = Enum.IsDefined(Language) ? Language : UiLanguage.Ru,
            ActivePlan = ActivePlan?.Trim() ?? string.Empty,
            PlanStart = PlanLibrary.IsValidPlanStartDate(PlanStart?.Trim()) ? PlanStart!.Trim() : string.Empty,
            VoiceEngine = NormalizeVoiceEngine(VoiceEngine),
            VoiceRate = ClampVoiceRate(VoiceRate),
        };
    }
}

/// <summary>
/// Typed settings stored as one canonical JSON document under meta('ui_settings').
/// Reads are lenient (a broken document or a broken field yields the default, never an
/// exception); writes are canonical (fixed key order, values normalized first) and keep
/// unknown top-level keys already in the database, so another build's keys survive.
/// Key names of the Flutter app's meta('settings') document are deliberately not reused:
/// that document stores integer enum indices and both apps may share one userdata.db.
/// </summary>
public sealed class ReaderSettingsStore
{
    private static readonly string[] KnownKeys =
    {
        "version", "theme", "fontScale", "readingFont", "readerMode", "layers",
        "xrefModule", "interlinearModule", "interlinear", "compareModule", "studyPaneRatio",
        "moduleCacheMb", "position", "uiLang",
        "activePlan", "planStart", "voiceEngine", "voiceRate",
    };

    private readonly UserData _userData;

    public ReaderSettingsStore(UserData userData)
    {
        _userData = userData;
    }

    /// <summary>Read settings from meta('ui_settings'); a missing or broken document yields defaults.</summary>
    public ReaderSettings Load() => Parse(_userData.MetaGet(ReaderSettings.MetaKey));

    /// <summary>Normalize and write settings, keeping unknown top-level keys of the stored document.</summary>
    public void Save(ReaderSettings settings)
    {
        var normalized = (settings ?? ReaderSettings.Default).Normalized();
        var extras = ReadUnknownTopLevel(_userData.MetaGet(ReaderSettings.MetaKey));
        _userData.MetaSet(ReaderSettings.MetaKey, SerializeCore(normalized, extras));
    }

    /// <summary>Load, apply <paramref name="change"/>, save and return the stored result.</summary>
    public ReaderSettings Update(Func<ReaderSettings, ReaderSettings> change)
    {
        var next = (change ?? throw new ArgumentNullException(nameof(change)))(Load()).Normalized();
        Save(next);
        return next;
    }

    /// <summary>Pure parse of the stored document; never throws, broken fields become defaults.</summary>
    public static ReaderSettings Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ReaderSettings.Default;
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return ReaderSettings.Default;
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ReaderSettings.Default;
            }
            return new ReaderSettings
            {
                Theme = ParseEnum(root, "theme", new Dictionary<string, UiTheme>(StringComparer.OrdinalIgnoreCase)
                {
                    ["light"] = UiTheme.Light,
                    ["dark"] = UiTheme.Dark,
                    ["system"] = UiTheme.System,
                }, UiTheme.System),
                FontScale = ParseDouble(root, "fontScale", ReaderSettings.DefaultFontScale),
                ReadingFont = ParseString(root, "readingFont", ReaderSettings.DefaultReadingFont),
                ReaderMode = ParseEnum(root, "readerMode", new Dictionary<string, ReaderMode>(StringComparer.OrdinalIgnoreCase)
                {
                    ["reading"] = ReaderMode.Reading,
                    ["study"] = ReaderMode.Study,
                }, ReaderMode.Reading),
                Layers = ParseLayers(root),
                XrefModule = ParseString(root, "xrefModule", string.Empty),
                InterlinearModule = ParseString(root, "interlinearModule", string.Empty),
                Interlinear = ParseBool(root, "interlinear", false),
                CompareModule = ParseString(root, "compareModule", string.Empty),
                StudyPaneRatio = ParseDouble(root, "studyPaneRatio", ReaderSettings.DefaultStudyPaneRatio),
                ModuleCacheMb = ParseInt(root, "moduleCacheMb", ReaderSettings.DefaultModuleCacheMb),
                Position = ParsePosition(root),
                Language = ParseEnum(root, "uiLang", new Dictionary<string, UiLanguage>(StringComparer.OrdinalIgnoreCase)
                {
                    ["ru"] = UiLanguage.Ru,
                    ["en"] = UiLanguage.En,
                }, UiLanguage.Ru),
                ActivePlan = ParseString(root, "activePlan", string.Empty),
                PlanStart = ParseString(root, "planStart", string.Empty),
                VoiceEngine = ParseString(root, "voiceEngine", ReaderSettings.VoiceEngineAuto),
                VoiceRate = ParseDouble(root, "voiceRate", TtsVoiceDefaults.Rate),
            }.Normalized();
        }
    }

    /// <summary>Canonical serialization: fixed key order, values normalized.</summary>
    public static string Serialize(ReaderSettings settings) => SerializeCore((settings ?? ReaderSettings.Default).Normalized(), null);

    private static string SerializeCore(ReaderSettings settings, IReadOnlyList<KeyValuePair<string, string>>? extras)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", ReaderSettings.SchemaVersion);
            writer.WriteString("theme", settings.Theme.ToString().ToLowerInvariant());
            writer.WriteNumber("fontScale", settings.FontScale);
            writer.WriteString("readingFont", settings.ReadingFont);
            writer.WriteString("readerMode", settings.ReaderMode.ToString().ToLowerInvariant());
            writer.WriteStartObject("layers");
            writer.WriteBoolean("xrefs", settings.Layers.Xrefs);
            writer.WriteBoolean("compare", settings.Layers.Compare);
            writer.WriteBoolean("footnotes", settings.Layers.Footnotes);
            writer.WriteBoolean("strongs", settings.Layers.Strongs);
            writer.WriteEndObject();
            writer.WriteString("xrefModule", settings.XrefModule);
            writer.WriteString("interlinearModule", settings.InterlinearModule);
            writer.WriteBoolean("interlinear", settings.Interlinear);
            writer.WriteString("compareModule", settings.CompareModule);
            writer.WriteNumber("studyPaneRatio", settings.StudyPaneRatio);
            writer.WriteNumber("moduleCacheMb", settings.ModuleCacheMb);
            writer.WriteStartObject("position");
            writer.WriteString("module", settings.Position.Module);
            writer.WriteString("book", settings.Position.Book);
            writer.WriteNumber("chapter", settings.Position.Chapter);
            writer.WriteNumber("verse", settings.Position.Verse);
            writer.WriteEndObject();
            writer.WriteString("uiLang", settings.Language.ToString().ToLowerInvariant());
            writer.WriteString("activePlan", settings.ActivePlan);
            writer.WriteString("planStart", settings.PlanStart);
            writer.WriteString("voiceEngine", settings.VoiceEngine);
            writer.WriteNumber("voiceRate", settings.VoiceRate);
            if (extras is not null)
            {
                foreach (var (name, raw) in extras)
                {
                    writer.WritePropertyName(name);
                    writer.WriteRawValue(raw, skipInputValidation: true);
                }
            }
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Top-level keys of a stored document this build does not know, sorted by name.</summary>
    private static IReadOnlyList<KeyValuePair<string, string>>? ReadUnknownTopLevel(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var extras = new List<KeyValuePair<string, string>>();
            foreach (var property in root.EnumerateObject())
            {
                if (Array.IndexOf(KnownKeys, property.Name) >= 0)
                {
                    continue;
                }
                extras.Add(new KeyValuePair<string, string>(property.Name, property.Value.GetRawText()));
            }
            extras.Sort(static (x, y) => string.CompareOrdinal(x.Key, y.Key));
            return extras.Count == 0 ? null : extras;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGet(JsonElement root, string name, out JsonElement value)
    {
        if (root.TryGetProperty(name, out value))
        {
            return true;
        }
        value = default;
        return false;
    }

    private static TEnum ParseEnum<TEnum>(JsonElement root, string name,
        Dictionary<string, TEnum> map, TEnum fallback)
    {
        if (!TryGet(root, name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return fallback;
        }
        var text = value.GetString();
        return text is not null && map.TryGetValue(text, out var parsed) ? parsed : fallback;
    }

    private static double ParseDouble(JsonElement root, string name, double fallback)
    {
        if (!TryGet(root, name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return fallback;
        }
        return value.TryGetDouble(out var number) && double.IsFinite(number) ? number : fallback;
    }

    private static bool ParseBool(JsonElement root, string name, bool fallback)
    {
        if (!TryGet(root, name, out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return fallback;
        }
        return value.GetBoolean();
    }

    private static int ParseInt(JsonElement root, string name, int fallback)
    {
        if (!TryGet(root, name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return fallback;
        }
        return value.TryGetInt32(out var number) ? number : fallback;
    }

    private static string ParseString(JsonElement root, string name, string fallback)
    {
        if (!TryGet(root, name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return fallback;
        }
        return value.GetString() ?? fallback;
    }

    private static ReaderLayerSet ParseLayers(JsonElement root)
    {
        if (!TryGet(root, "layers", out var layers) || layers.ValueKind != JsonValueKind.Object)
        {
            return ReaderLayerSet.Default;
        }
        bool Flag(string name, bool fallback) =>
            layers.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? value.GetBoolean()
                : fallback;
        var defaults = ReaderLayerSet.Default;
        return new ReaderLayerSet(
            Flag("xrefs", defaults.Xrefs),
            Flag("compare", defaults.Compare),
            Flag("footnotes", defaults.Footnotes),
            Flag("strongs", defaults.Strongs));
    }

    private static ReadingPosition ParsePosition(JsonElement root)
    {
        if (!TryGet(root, "position", out var position) || position.ValueKind != JsonValueKind.Object)
        {
            return ReadingPosition.Default;
        }
        var defaults = ReadingPosition.Default;
        return new ReadingPosition(
            ParseString(position, "module", defaults.Module),
            ParseString(position, "book", defaults.Book),
            ParseInt(position, "chapter", defaults.Chapter),
            ParseInt(position, "verse", defaults.Verse)).Normalized();
    }
}
