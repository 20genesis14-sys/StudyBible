using System;
using System.IO;

namespace StudyBible.Tests;

/// <summary>
/// Real-data fixture for the AwAUI UI-layer tests: the data directory comes from
/// STUDYBIBLE_DATA (docs/BUILD.md), falling back to the local /home/ged300/StudyBible-data.
/// External texts are never committed — without the fixture the tests that need a module
/// no-op, the same convention as UserDataFlutterOracleTests.
/// </summary>
internal static class AwAuiTestData
{
    internal static string? DataDirectory()
    {
        var env = Environment.GetEnvironmentVariable("STUDYBIBLE_DATA");
        if (!string.IsNullOrEmpty(env) && Directory.Exists(env))
        {
            return Path.GetFullPath(env);
        }
        const string fallback = "/home/ged300/StudyBible-data";
        return Directory.Exists(fallback) ? fallback : null;
    }

    internal static string? ModuleFile(string name)
    {
        var data = DataDirectory();
        if (data is null)
        {
            return null;
        }
        var path = Path.Combine(data, "modules", name);
        return File.Exists(path) ? path : null;
    }

    internal static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sbm2-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal static string NewTempUserData()
    {
        var dir = NewTempDir();
        return Path.Combine(dir, "userdata.db");
    }

    /// <summary>Link (or copy when linking is not allowed) a real module file into a temp modules directory.</summary>
    internal static string LinkModule(string modulesDir, string name, string? sourceOverride = null)
    {
        Directory.CreateDirectory(modulesDir);
        var source = sourceOverride ?? ModuleFile(name)
            ?? throw new InvalidOperationException("module fixture missing: " + name);
        var link = Path.Combine(modulesDir, name);
        try
        {
            File.CreateSymbolicLink(link, source);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            File.Copy(source, link, overwrite: true);
        }
        return link;
    }
}
