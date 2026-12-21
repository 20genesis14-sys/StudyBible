using System;
using System.Globalization;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Application state shared by the shell and the routed screens: interface language,
// theme, and the reader position the navigation rail resumes. Pure [State] cells —
// no MVVM bindings, which silently break under NativeAOT.
internal static class AppSettings
{
    public const string TranslationDefault = "russyn";
    public const string BookDefault = "GEN";
    public const int ChapterDefault = 1;

    /// <summary>Window width from which the book and chapter grids take their wide lane count.</summary>
    public const double WideWindowWidth = 1000;

    /// <summary>Below this width the shell swaps its rail for the bottom navigation bar.</summary>
    public const double NarrowWindowWidth = 600;

    public static State<string> Language { get; } = new(DetectLanguage());
    /// <summary>Effective dark appearance of the shell (light, or the stored dark theme).</summary>
    public static State<bool> IsDark { get; } = new(false);
    /// <summary>Stored colour theme: System follows the launch default of the shell.</summary>
    public static State<StudyBible.UI.AwAUI.UiTheme> Theme { get; } =
        new(StudyBible.UI.AwAUI.UiTheme.System);
    /// <summary>Reading pane mode: the reading flow or the Study layout with the verse panel.</summary>
    public static State<StudyBible.UI.AwAUI.ReaderMode> ReaderMode { get; } =
        new(StudyBible.UI.AwAUI.ReaderMode.Reading);

    /// <summary>Parallel translation of the Study panel; mirrors the stored compareModule.</summary>
    public static State<string> ParallelModule { get; } = new(string.Empty);

    /// <summary>Share of the reading split the Study pane takes on a wide window (OQ 98).</summary>
    public static State<double> StudyPaneRatio { get; } =
        new(StudyBible.UI.AwAUI.ReaderSettings.DefaultStudyPaneRatio);

    /// <summary>Reading text size factor (0.5–3.0); mirrors the stored reader settings.</summary>
    public static State<double> FontScale { get; } = new(StudyBible.UI.AwAUI.ReaderSettings.DefaultFontScale);

    /// <summary>Family of the verse text; mirrors the stored reader settings.</summary>
    public static State<string> ReadingFont { get; } =
        new(StudyBible.UI.AwAUI.ReaderSettings.DefaultReadingFont);

    /// <summary>Enabled reading-pane layers; mirrors the stored reader settings.</summary>
    public static State<StudyBible.UI.AwAUI.ReaderLayerSet> Layers { get; } =
        new(StudyBible.UI.AwAUI.ReaderLayerSet.Default);

    /// <summary>Cross-reference module id; empty picks the shared consensus module.</summary>
    public static State<string> XrefModule { get; } = new(string.Empty);

    /// <summary>Original-text module id of the interlinear; empty runs the automatic probe (OQ 102).</summary>
    public static State<string> InterlinearModule { get; } = new(string.Empty);

    /// <summary>Disk budget of the unpacked-module cache in MiB (100–2000).</summary>
    public static State<int> ModuleCacheMb { get; } =
        new(StudyBible.UI.AwAUI.ReaderSettings.DefaultModuleCacheMb);

    /// <summary>
    /// Revision bumped on every stored-settings change and on a catalog rescan: screens that
    /// do not read a specific cell (the reading screen's font scale) read this one to rebuild.
    /// </summary>
    public static State<int> SettingsRevision { get; } = new(0);

    public static State<string> Translation { get; } = new(TranslationDefault);
    public static State<string> Book { get; } = new(BookDefault);
    public static State<int> Chapter { get; } = new(ChapterDefault);

    /// <summary>Width of the window root as last laid out; AppShell keeps it current.</summary>
    public static State<double> WindowWidth { get; } = new(0);

    /// <summary>Height of the window root as last laid out; the shell sets it as its own height.</summary>
    public static State<double> WindowHeight { get; } = new(0);

    public static bool IsWide => WindowWidth.Value >= WideWindowWidth;

    public static bool IsNarrow => WindowWidth.Value > 0 && WindowWidth.Value < NarrowWindowWidth;

    // ru/en interface, oriented on the system locale; anything else falls back to en.
    private static string DetectLanguage()
    {
        string tag = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return string.Equals(tag, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
    }
}
