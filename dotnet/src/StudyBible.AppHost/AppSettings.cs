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
    public static State<bool> IsDark { get; } = new(false);
    /// <summary>Reading pane mode: the reading flow or the Study layout with the verse panel.</summary>
    public static State<StudyBible.UI.AwAUI.ReaderMode> ReaderMode { get; } =
        new(StudyBible.UI.AwAUI.ReaderMode.Reading);

    /// <summary>Parallel translation picked in the Study panel; empty until the user picks one.</summary>
    public static State<string> ParallelModule { get; } = new(string.Empty);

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
