using System;
using System.IO;
using Android.App;
using Android.Content.PM;
using AwAUI.Android;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Rhi.Gles;
using AwAUI.Rhi.Vulkan;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using StudyBible.UI.AwAUI;
using StudyBible.AppHost.Android;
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

    // One AwAUI Application per process: Android can create this Activity before the previous
    // one is destroyed (relaunch with CLEAR_TASK, hot start after an install), and the old
    // attachment still holds Application.Current, so Attach would throw "Another Application
    // is already running". The previous session is therefore released before the new lifetime
    // attaches; the old Activity's OnDestroy then finds its session already disposed.
    private static readonly object SessionGate = new();
    private static Session? s_session;

    protected override IDisposable? OnAttachPlatform(AndroidPlatform platform, Bundle? savedInstanceState)
    {
        ReleasePreviousSession();
        PrepareDataDirectory();
        StartReaderSession();
        // Read-aloud (Stage 4 M5): the system TextToSpeech voice and the media session
        // service. Without this the shell keeps the no-engine platform of the desktop host.
        TtsHost.Platform = new AndroidTtsPlatform(this);

        RenderBackend renderer = CreateRenderer();
        renderer.Degraded += static message => global::Android.Util.Log.Warn("AwAUI", "renderer degraded: " + message);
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

        var session = new Session(lifetime.Attach(new StudyBibleApplication()), renderer);
        lock (SessionGate)
        {
            s_session = session;
        }
        return session;
    }

    // Renderer probe for the Vulkan A/B (0.3.13): a renderer.txt file in the data directory
    // (adb-pushable, since apps cannot receive env vars) switches the backend. "vulkan" picks
    // VulkanRenderer.CreateDeferred, which initializes the device against the window surface at
    // first render target creation and degrades to software with a log line on failure; anything
    // else (or no file) keeps the GLES default.
    private static RenderBackend CreateRenderer()
    {
        string? mode = null;
        try
        {
            string? data = System.Environment.GetEnvironmentVariable(StudyBible.UI.AwAUI.AppPaths.DataEnvVar);
            if (!string.IsNullOrEmpty(data))
            {
                string flag = Path.Combine(data, "renderer.txt");
                if (File.Exists(flag)) mode = File.ReadAllText(flag).Trim();
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
        if (string.Equals(mode, "vulkan", StringComparison.OrdinalIgnoreCase))
        {
            global::Android.Util.Log.Warn("AwAUI", "renderer.txt: vulkan selected");
            return VulkanRenderer.CreateDeferred(preferGpu: true);
        }
        return GlesRenderer.Create(preferGpu: true);
    }

    private static void ReleasePreviousSession()
    {
        Session? previous;
        lock (SessionGate)
        {
            previous = s_session;
            s_session = null;
        }
        previous?.Dispose();
    }

    // The shell screens read ReaderSession (the one AppServices plus the settings mirror),
    // which the desktop entry point starts in Program.Main before the window mounts. Android has
    // no Program.cs, so the host starts it once per process here, after the data directory env
    // var is set and before the lifetime attaches; a relaunch in the same process reuses it.
    private static bool s_readerStarted;

    private static void StartReaderSession()
    {
        if (s_readerStarted)
        {
            return;
        }
        ReaderSession.Start(forceDark: false);
        s_readerStarted = true;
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
        Directory.CreateDirectory(Path.Combine(data, StudyBible.UI.AwAUI.AppPaths.ModulesFolder));
        System.Environment.SetEnvironmentVariable(StudyBible.UI.AwAUI.AppPaths.DataEnvVar, data);
    }

    // Idempotent: the same session is disposed twice on a relaunch — once by
    // ReleasePreviousSession and again by the old Activity's OnDestroy.
    private sealed class Session : IDisposable
    {
        private readonly IDisposable _application;
        private readonly RenderBackend _renderer;
        private bool _disposed;

        public Session(IDisposable application, RenderBackend renderer)
        {
            _application = application;
            _renderer = renderer;
        }

        public void Dispose()
        {
            lock (SessionGate)
            {
                if (_disposed) return;
                _disposed = true;
                if (ReferenceEquals(s_session, this)) s_session = null;
            }
            try
            {
                _application.Dispose();
            }
            finally
            {
                _renderer.Dispose();
            }
        }
    }
}
