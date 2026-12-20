// StudyBible reader app host (Stage 3, M1): the windowed AwAUI host for the reader
// shell. AwAUI.Desktop.Linux registers the Linux desktop backend through a module
// initializer the package compiles into this assembly, so referencing the package
// is all the bootstrap needs. The shell and its routes are backend-agnostic.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using AwAUI.Desktop;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace StudyBible.AppHost;

internal static class Program
{
    private const string FontResourcePrefix = "StudyBible.AppHost.Fonts.";

    // Only the faces Stage 3 actually sets: Literata regular/italic/bold, Gentium
    // Book Plus regular/bold and one weight of Noto Serif Hebrew. The variable
    // *-VF files stay out of the binary (memory budget), and AwAUI has no WOFF
    // decoder — ttf/otf only.
    private static readonly string[] FontFiles =
    [
        "Literata-Regular.ttf",
        "Literata-Italic.ttf",
        "Literata-W700.ttf",
        "GentiumBookPlus-Regular.ttf",
        "GentiumBookPlus-Bold.ttf",
        "NotoSerifHebrew.ttf",
    ];

    public static int Main(string[] args)
    {
        bool preferGpu = Array.IndexOf(args, "--software") < 0;
        bool forceDark = Array.IndexOf(args, "--dark") >= 0;
        AppSettings.IsDark.Value = forceDark;
        ReaderSession.Start(forceDark);

        return AwAppBuilder.Create()
            .UsePlatformDetect()
            .UseGpuRenderer(preferGpu)
            .ConfigureFonts(RegisterFonts)
            .UseDefaultTextEngine()
            .ConfigureHost(host => host.UseFluentTheme())
            .UseStyleSheet(ShellStyles.Css, "StudyBible.AppHost.ShellStyles.css")
            .RunApplication(new StudyBibleApplication(), args);
    }

    private static void RegisterFonts(FontCollection fonts)
    {
        var loaded = new List<string>(FontFiles.Length);
        foreach (string file in FontFiles)
        {
            byte[]? bytes = TryLoadFont(file);
            if (bytes is null) continue;
            fonts.Register(bytes);
            loaded.Add(file);
        }
        // Without an embedded face the engine keeps the system fonts; the generic
        // families only point at embedded text when one actually registered.
        if (loaded.Count == 0) return;
        foreach (string family in new[] { "sans-serif", "serif", "system-ui", "ui-sans-serif", "ui-serif" })
            fonts.SetGenericFamily(family, "Literata");
    }

    private static byte[]? TryLoadFont(string fileName)
    {
        using Stream? stream = typeof(Program).Assembly.GetManifestResourceStream(FontResourcePrefix + fileName);
        if (stream is null) return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
