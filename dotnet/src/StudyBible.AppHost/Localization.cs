namespace StudyBible.AppHost;

// Minimal ru/en strings, same shape as the Flutter reader (apps/studybible-flutter
// lib/l10n.dart): tr(ru, en) picks by the interface language. Reading AppSettings
// .Language.Value inside Tr subscribes the calling component to language changes.
internal static class Localization
{
    public static string Tr(string ru, string en) => AppSettings.Language.Value == "ru" ? ru : en;
}
