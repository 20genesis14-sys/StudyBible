using AwAUI.UI;

namespace StudyBible.AppHost;

// Placeholder settings: theme and interface language, the two switches the shell
// already honours. Saved preferences arrive with the settings store.
internal sealed class SettingsScreen : Component
{
    protected override Node Build()
    {
        bool dark = AppSettings.IsDark.Value;
        bool ru = AppSettings.Language.Value == "ru";

        return new Div
        {
            Class = "page",
            Children =
            {
                new Text(Localization.Tr("Настройки", "Settings")) { Class = "page-title" },
                new Text(Localization.Tr("Заглушка: тема и язык интерфейса.",
                    "Placeholder: theme and interface language."))
                { Class = "page-subtitle" },
                new Div
                {
                    Class = "card",
                    Children =
                    {
                        new Text(Localization.Tr("Тема", "Theme")) { Class = "card-title" },
                        new Div
                        {
                            Class = "row",
                            Children =
                            {
                                new Div
                                {
                                    Class = dark ? "pill" : "pill active",
                                    Children = new NodeList { new Text(Localization.Tr("Светлая", "Light")) },
                                    OnClick = _ => AppSettings.IsDark.Value = false,
                                },
                                new Div
                                {
                                    Class = dark ? "pill active" : "pill",
                                    Children = new NodeList { new Text(Localization.Tr("Тёмная", "Dark")) },
                                    OnClick = _ => AppSettings.IsDark.Value = true,
                                },
                            },
                        },
                    },
                },
                new Div
                {
                    Class = "card",
                    Children =
                    {
                        new Text(Localization.Tr("Язык", "Language")) { Class = "card-title" },
                        new Div
                        {
                            Class = "row",
                            Children =
                            {
                                new Div
                                {
                                    Class = ru ? "pill active" : "pill",
                                    Children = new NodeList { new Text("Русский") },
                                    OnClick = _ => AppSettings.Language.Value = "ru",
                                },
                                new Div
                                {
                                    Class = ru ? "pill" : "pill active",
                                    Children = new NodeList { new Text("English") },
                                    OnClick = _ => AppSettings.Language.Value = "en",
                                },
                            },
                        },
                        new Text(Localization.Tr(
                            "По умолчанию язык берётся из системной локали.",
                            "By default the language follows the system locale."))
                        { Class = "muted" },
                    },
                },
            },
        };
    }
}
