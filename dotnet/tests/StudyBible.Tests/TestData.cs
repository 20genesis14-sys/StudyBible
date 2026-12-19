using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;

namespace StudyBible.Tests;

/// <summary>Embedded golden fixtures from <c>data/tests/</c> (linked resources).</summary>
internal static class TestData
{
    internal static string Text(string logicalName)
    {
        var asm = typeof(TestData).Assembly;
        using var stream = asm.GetManifestResourceStream(logicalName)
            ?? throw new System.InvalidOperationException($"embedded resource missing: {logicalName}");
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        return reader.ReadToEnd();
    }

    internal static List<string[]> Rows(string logicalName)
    {
        var rows = new List<string[]>();
        var lines = Text(logicalName).Split('\n');
        foreach (var raw in lines.Skip(1))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim().Length == 0)
            {
                continue;
            }
            rows.Add(line.Split('\t'));
        }
        return rows;
    }

    internal static byte[] Bytes(string logicalName)
    {
        var asm = typeof(TestData).Assembly;
        using var stream = asm.GetManifestResourceStream(logicalName)
            ?? throw new System.InvalidOperationException($"embedded resource missing: {logicalName}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static string[] Skip(string[] a, int n) => a[n..];
}
