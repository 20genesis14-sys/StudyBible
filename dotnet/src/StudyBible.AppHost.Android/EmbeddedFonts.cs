using System;
using System.Collections.Generic;
using System.IO;
using AwAUI.Text;

namespace StudyBible.AppHost;

// Embedded faces of the reader (ttf only: AwAUI's text stack has no WOFF decoder) with the
// same LogicalNames the desktop host uses, loaded from this assembly's resources.
internal static class EmbeddedFonts
{
    private const string FontResourcePrefix = "StudyBible.AppHost.Fonts.";

    // Only the faces Stage 3 actually sets: Literata regular/italic/bold, Gentium
    // Book Plus regular/bold and one weight of Noto Serif Hebrew. The variable *-VF files
    // stay out of the binary (memory budget).
    private static readonly string[] FontFiles =
    [
        "Literata-Regular.ttf",
        "Literata-Italic.ttf",
        "Literata-W700.ttf",
        "GentiumBookPlus-Regular.ttf",
        "GentiumBookPlus-Bold.ttf",
        "NotoSerifHebrew.ttf",
    ];

    public static void Register(FontCollection fonts)
    {
        var loaded = new List<string>(FontFiles.Length);
        foreach (string file in FontFiles)
        {
            byte[]? bytes = TryLoad(file);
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

    private static byte[]? TryLoad(string fileName)
    {
        using Stream? stream = typeof(EmbeddedFonts).Assembly.GetManifestResourceStream(FontResourcePrefix + fileName);
        if (stream is null) return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
