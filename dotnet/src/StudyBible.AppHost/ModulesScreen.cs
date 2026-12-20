using AwAUI.UI;

namespace StudyBible.AppHost;

// Stub screen: the module list, import and removal land with the data layer.
internal sealed class ModulesScreen : Component
{
    protected override Node Build() => new Div
    {
        Class = "page",
        Children =
        {
            new Text(Localization.Tr("Библиотека", "Library")) { Class = "page-title" },
            new Text(Localization.Tr(
                "Заглушка: модули переводов и словарей появятся вместе с импортом.",
                "Stub: translation and dictionary modules arrive with import."))
            { Class = "page-subtitle" },
        },
    };
}
