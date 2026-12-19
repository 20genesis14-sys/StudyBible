using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace StudyBible.Core;

/// <summary>
/// Built-in data files (books.tsv, *.vrs, verse_map.tsv, voice dictionaries)
/// embedded as assembly resources. Reading a manifest resource is not
/// filesystem IO: the bytes are inside the assembly itself, so the core keeps
/// its zero-IO guarantee on every platform including NativeAOT and WASM.
/// </summary>
internal static class EmbeddedData
{
    internal static string Text(string logicalName)
    {
        var asm = typeof(EmbeddedData).Assembly;
        using var stream = asm.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"embedded resource missing: {logicalName}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
