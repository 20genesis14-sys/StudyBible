using AwAUI.Router;
using AwAUI.UI;

namespace StudyBible.AppHost;

// Window root: owns the router and mounts it through a RouterView. The shell route
// (AppShell) renders inside that view and receives the router context from it; the
// routed screens render into the shell's RouterOutlet.
internal sealed class AppRoot : Component
{
    private readonly Router _router = StudyBibleRoutes.Create();

    protected override Node Build() => new RouterView { Router = _router, Class = "router-view" };
}
