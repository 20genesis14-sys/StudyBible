using AwAUI.Router;
using AwAUI.UI;
using Button = AwAUI.Controls.Button;

namespace StudyBible.AppHost;

internal sealed class NotFoundScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        return new Div
        {
            Class = "page",
            Children =
            {
                new Text(Localization.Tr("Страница не найдена", "Page not found")) { Class = "page-title" },
                new Text(router.FullPath) { Class = "page-subtitle" },
                new Div
                {
                    Class = "row",
                    Children =
                    {
                        new Button
                        {
                            IsAccent = true,
                            Children = new NodeList { new Text(Localization.Tr("На главную", "Go home")) },
                            OnClick = ev => { _ = router.GoAsync(StudyBibleRoutes.HomePath); },
                        },
                    },
                },
            },
        };
    }
}
