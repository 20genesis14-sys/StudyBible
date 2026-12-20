using System;
using System.Globalization;
using AwAUI.UI;

namespace StudyBible.AppHost;

// Application state shared by the shell and the routed screens: interface language,
// theme, and the reader position the navigation rail resumes. Pure [State] cells —
// no MVVM bindings, which silently break under NativeAOT.
internal static class AppSettings
{
    public const string TranslationDefault = "russyn";
    public const string BookDefault = "GEN";
    public const int ChapterDefault = 1;

    public static State<string> Language { get; } = new(DetectLanguage());
    public static State<bool> IsDark { get; } = new(false);
    public static State<string> Translation { get; } = new(TranslationDefault);
    public static State<string> Book { get; } = new(BookDefault);
    public static State<int> Chapter { get; } = new(ChapterDefault);

    // ru/en interface, oriented on the system locale; anything else falls back to en.
    private static string DetectLanguage()
    {
        string tag = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return string.Equals(tag, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
    }
}
