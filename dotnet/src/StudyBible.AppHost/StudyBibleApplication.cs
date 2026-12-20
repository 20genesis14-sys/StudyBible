using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;

namespace StudyBible.AppHost;

// Desktop/Android-activity bridge: the host hands one lifetime to the application,
// and both shapes mount the same reader shell.
internal sealed class StudyBibleApplication : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "StudyBible",
                    Size = new Size(1120, 760),
                })
                {
                    Content = new AppRoot(),
                    MinWidth = 720,
                    MinHeight = 480,
                };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = new AppRoot();
                break;
        }
    }
}
