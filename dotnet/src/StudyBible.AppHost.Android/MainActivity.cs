using System;
using System.IO;
using Android.App;
using Android.Content.PM;
using AwAUI.Android;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Rhi.Gles;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using StudyBible.UI.AwAUI;
using Bundle = Android.OS.Bundle;

namespace StudyBible.AppHost;

// Android host of the reader shell (Stage 3, M1b). Same shell sources as the desktop host,
// one SingleViewApplicationLifetime over the AwAUI.Android platform and GLES renderer;
// the shell and its routes stay backend-agnostic.
[Activity(
    Label = "StudyBible",
    MainLauncher = true,
    Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation
        | ConfigChanges.ScreenSize
        | ConfigChanges.KeyboardHidden
        | ConfigChanges.SmallestScreenSize
        | ConfigChanges.ScreenLayout
        | ConfigChanges.UiMode
        | ConfigChanges.FontScale)]
public sealed class MainActivity : AwAUIAndroidActivity
{
    // The shell stylesheet is written for a desktop window that starts below the system
    // bar; Android draws edge to edge, so the host pads the shell out of the status and
    // navigation bars. env(safe-area-inset-*) is the AwAUI bridge for the window insets,
    // and the pipeline recomputes it on rotation and IME changes.
    private const string SafeAreaCss = """
        .app-shell {
            box-sizing: border-box;
            padding-top: env(safe-area-inset-top);
            padding-bottom: env(safe-area-inset-bottom);
            padding-left: env(safe-area-inset-left);
            padding-right: env(safe-area-inset-right);
        }
        """;

    protected override IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState)
    {
        PrepareDataDirectory();

        RenderBackend renderer = GlesRenderer.Create(preferGpu: true);
        var fonts = new FontCollection { SystemFonts = SystemFonts.Default };
        EmbeddedFonts.Register(fonts);
        var textEngine = new DefaultTextEngine(fonts);

        WindowImpl window = platform.CreateWindow(new WindowOptions { Title = "StudyBible" });
        var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, textEngine)
        {
            HostConfiguring = host =>
            {
                host.UseFluentTheme();
                host.AddStyleSheet(ShellStyles.Css, "StudyBible.AppHost.ShellStyles.css");
                host.AddStyleSheet(SafeAreaCss, "StudyBible.AppHost.Android.SafeArea.css");
            },
        };

        return new Session(lifetime.Attach(new StudyBibleApplication()), renderer);
    }

    // Android has no home directory to read data from: the data directory is the app's
    // external files dir (adb-reachable, no storage permission), with the internal files
    // dir as fallback. AppPaths resolves the env var first, so screens creating AppServices
    // without an explicit path land here.
    private void PrepareDataDirectory()
    {
        string? data = null;
        try
        {
            data = GetExternalFilesDir(null)?.AbsolutePath;
        }
        catch (Java.IO.IOException)
        {
        }
        if (string.IsNullOrEmpty(data)) data = FilesDir?.AbsolutePath;
        if (string.IsNullOrEmpty(data)) data = CacheDir?.AbsolutePath;
        if (string.IsNullOrEmpty(data)) return;

        Directory.CreateDirectory(data);
        Directory.CreateDirectory(Path.Combine(data, AppPaths.ModulesFolder));
        System.Environment.SetEnvironmentVariable(AppPaths.DataEnvVar, data);
    }

    private sealed class Session : IDisposable
    {
        private readonly IDisposable _application;
        private readonly RenderBackend _renderer;

        public Session(IDisposable application, RenderBackend renderer)
        {
            _application = application;
            _renderer = renderer;
        }

        public void Dispose()
        {
            _application.Dispose();
            _renderer.Dispose();
        }
    }
}
