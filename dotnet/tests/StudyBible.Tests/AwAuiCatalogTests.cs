using System;
using System.IO;
using System.Linq;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Module catalog scan over real module files (STUDYBIBLE_DATA/modules): metadata, books
/// with chapter counts, deterministic order, totals independent of file order, and
/// unreadable files reported as failures instead of exceptions.
/// </summary>
public class AwAuiCatalogTests
{
    private static string BuildModulesDir()
    {
        var dir = AwAuiTestData.NewTempDir();
        AwAuiTestData.LinkModule(dir, "russyn.sb");
        AwAuiTestData.LinkModule(dir, "engbsb.sb");
        AwAuiTestData.LinkModule(dir, "openbible-xrefs.sb");
        AwAuiTestData.LinkModule(dir, "xrefs-consensus-plus.sbz");
        File.WriteAllText(Path.Combine(dir, "broken.sb"), "not a module at all");
        File.WriteAllBytes(Path.Combine(dir, "empty.sb"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(dir, "ignored.sb.bak-2022"), "backup");
        return dir;
    }

    [Fact]
    public void Real_modules_directory_scans_into_metadata_and_books()
    {
        AwAuiTestData.RequireDataDirectory();
        var dir = BuildModulesDir();
        var cache = Path.Combine(dir, ".sbcache");
        var catalog = ModuleCatalog.Scan(dir, cache);

        Assert.NotEmpty(catalog.Modules);
        foreach (var module in catalog.Modules)
        {
            Assert.False(string.IsNullOrEmpty(module.Id));
            Assert.False(string.IsNullOrEmpty(module.Title));
            Assert.False(string.IsNullOrEmpty(module.Language));
            Assert.False(string.IsNullOrEmpty(module.Versification));
            Assert.NotEmpty(module.Books);
            Assert.True(File.Exists(module.Path));
            foreach (var book in module.Books)
            {
                Assert.False(string.IsNullOrEmpty(book.Code));
                Assert.InRange(book.ChapterCount, 0, 200);
            }
            Assert.Equal(module.Books.Sum(b => b.ChapterCount), module.ChapterCount);
        }
        Assert.Contains(catalog.Modules, m => m.Language == "ru");
        Assert.Contains(catalog.Modules, m => Path.GetFileName(m.Path) == "openbible-xrefs.sb");
        // A compressed module is unpacked and scanned too.
        Assert.Contains(catalog.Modules, m => Path.GetExtension(m.Path) == ".sbz");
    }

    [Fact]
    public void Chapter_counts_are_the_chapters_the_module_carries()
    {
        AwAuiTestData.RequireDataDirectory();
        var dir = BuildModulesDir();
        var cache = Path.Combine(dir, ".sbcache");
        var catalog = ModuleCatalog.Scan(dir, cache);
        Assert.Contains(catalog.Modules, m => m.Id == "russyn");
        var russyn = catalog.Modules.Single(m => m.Id == "russyn");
        using var reader = ModuleReader.Open(russyn.Path, cache);
        Assert.True(reader.HasChapterListing);
        foreach (var book in russyn.Books)
        {
            Assert.Equal(reader.Chapters(book.Code).Count, book.ChapterCount);
        }
        Assert.Equal(50, russyn.Books.Single(b => b.Code == "GEN").ChapterCount);
        Assert.Equal(28, russyn.Books.Single(b => b.Code == "MAT").ChapterCount);
    }

    [Fact]
    public void Broken_files_become_failures_and_non_modules_are_ignored()
    {
        AwAuiTestData.RequireDataDirectory();
        var dir = BuildModulesDir();
        var catalog = ModuleCatalog.Scan(dir, Path.Combine(dir, ".sbcache"));
        var failed = catalog.Failures.Select(f => Path.GetFileName(f.Path)).ToList();
        Assert.Contains("broken.sb", failed);
        Assert.Contains("empty.sb", failed);
        Assert.DoesNotContain("ignored.sb.bak-2022", failed);
        Assert.DoesNotContain("ignored.sb.bak-2022", catalog.Modules.Select(m => Path.GetFileName(m.Path)));
        foreach (var failure in catalog.Failures)
        {
            Assert.False(string.IsNullOrEmpty(failure.Message));
        }
    }

    [Fact]
    public void Scan_order_does_not_change_the_result()
    {
        AwAuiTestData.RequireDataDirectory();
        var dir = BuildModulesDir();
        var cache = Path.Combine(dir, ".sbcache");
        var first = ModuleCatalog.Scan(dir, cache);
        var second = ModuleCatalog.Scan(dir, cache);
        Assert.Equal(first.Modules.Select(m => m.Id), second.Modules.Select(m => m.Id));
        Assert.Equal(first.Modules.Select(m => m.Id), first.Modules.Select(m => m.Id).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(first.Modules.Sum(m => m.BookCount), second.Modules.Sum(m => m.BookCount));
        Assert.Equal(first.Modules.Sum(m => m.ChapterCount), second.Modules.Sum(m => m.ChapterCount));
        Assert.Equal(first.Failures.Select(f => f.Path), second.Failures.Select(f => f.Path));
    }

    [Fact]
    public void Find_returns_the_module_or_null()
    {
        AwAuiTestData.RequireDataDirectory();
        var dir = BuildModulesDir();
        var catalog = ModuleCatalog.Scan(dir, Path.Combine(dir, ".sbcache"));
        var first = catalog.Modules[0];
        Assert.Equal(first, catalog.Find(first.Id));
        Assert.Null(catalog.Find("no-such-module"));
        Assert.Null(catalog.Find(null));
        Assert.Null(catalog.Find(string.Empty));
    }

    [Fact]
    public void Missing_directory_yields_an_empty_catalog()
    {
        var missing = Path.Combine(AwAuiTestData.NewTempDir(), "modules");
        var catalog = ModuleCatalog.Scan(missing);
        Assert.Empty(catalog.Modules);
        Assert.Empty(catalog.Failures);
        Assert.Null(catalog.Find("russyn"));
    }

    [Fact]
    public void Missing_fixture_fails_loudly_instead_of_passing_silently()
    {
        // No silent pass for a test that needs real modules: the guard throws with an
        // actionable message the moment the fixture is absent.
        var error = Assert.Throws<Xunit.Sdk.XunitException>(() => AwAuiTestData.Require(null, "data directory"));
        Assert.Contains("STUDYBIBLE_DATA/fixture missing", error.Message);
        Assert.Contains("STUDYBIBLE_DATA", error.Message);
        Assert.Null(AwAuiTestData.ModuleFile("no-such-module.sb"));
    }

    [Fact]
    public void Data_paths_follow_the_environment_and_the_home_default()
    {
        var explicitDir = AwAuiTestData.NewTempDir();
        Assert.Equal(Path.GetFullPath(explicitDir), AppPaths.DataDirectory(explicitDir));
        Assert.Equal(Path.Combine(Path.GetFullPath(explicitDir), "modules"), AppPaths.ModulesDirectory(explicitDir));
        Assert.Equal(Path.Combine(Path.GetFullPath(explicitDir), "userdata.db"), AppPaths.UserDataPath(explicitDir));

        var previous = Environment.GetEnvironmentVariable(AppPaths.DataEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(AppPaths.DataEnvVar, explicitDir);
            Assert.Equal(Path.GetFullPath(explicitDir), AppPaths.DataDirectory());
            Environment.SetEnvironmentVariable(AppPaths.DataEnvVar, null);
            Assert.EndsWith("StudyBible-data", AppPaths.DataDirectory());
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppPaths.DataEnvVar, previous);
        }
    }
}
