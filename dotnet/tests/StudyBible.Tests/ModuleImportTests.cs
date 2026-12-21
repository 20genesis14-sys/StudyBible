using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Module import of Stage 3 M7 over real module files: the chosen .sbz is validated, placed
/// into the modules directory, a replaced copy of the same module is retired to trash/ (never
/// deleted), the catalog re-scan makes the module live without a restart, the user records
/// re-link against the imported module, and the module survives the next launch. Refusals
/// (broken file, non-module extension, a name taken by another module, an empty meta.id) leave
/// modules/ and trash/ untouched; a failure after the move is reported with the installed state.
/// </summary>
public class ModuleImportTests
{
    private static string NewDataDir(params string[] modules)
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        foreach (var module in modules)
        {
            AwAuiTestData.LinkModule(modulesDir, module);
        }
        return dataDir;
    }

    private static string RealModule(string name) =>
        AwAuiTestData.Require(AwAuiTestData.ModuleFile(name), "module " + name);

    private static string CopyInto(string dataDir, string module, string fileName)
    {
        var inbox = Path.Combine(dataDir, "incoming");
        Directory.CreateDirectory(inbox);
        var target = Path.Combine(inbox, fileName);
        File.Copy(RealModule(module), target, overwrite: true);
        return target;
    }

    [Fact]
    public async Task Importing_a_real_sbz_adds_it_to_the_catalog_and_survives_a_restart()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        var source = CopyInto(dataDir, "engbsb.sbz", "engbsb.sbz");
        long sourceLength = new FileInfo(source).Length;

        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Null(services.Catalog.Find("engbsb"));
            var result = await ModuleImporter.ImportFileAsync(services, source);
            Assert.True(result.Ok, result.Message);
            Assert.Equal("engbsb", result.ModuleId);
            Assert.False(result.Replaced);
            Assert.NotNull(services.Catalog.Find("engbsb"));
            Assert.Equal("bible", services.Catalog.Find("engbsb")!.Kind);
            Assert.True(File.Exists(Path.Combine(services.ModulesDirectory, "engbsb.sbz")));
            Assert.Equal(new[] { "engbsb", "russyn" }, services.Catalog.Modules.Select(m => m.Id).ToArray());
        }
        Assert.Equal(sourceLength, new FileInfo(source).Length);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(dataDir, ModuleImporter.InboxFolder)));
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.NotNull(restarted.Catalog.Find("engbsb"));
            Assert.True(File.Exists(restarted.Catalog.Find("engbsb")!.Path));
        }
    }

    [Fact]
    public async Task Replacing_the_same_module_id_retires_the_old_file_to_trash()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        var source = CopyInto(dataDir, "russyn.sb", "russyn-new.sb");

        using var services = AppServices.Create(dataDir, userDataPath);
        var result = await ModuleImporter.ImportFileAsync(services, source);
        Assert.True(result.Ok, result.Message);
        Assert.Equal("russyn", result.ModuleId);
        Assert.True(result.Replaced);
        var module = services.Catalog.Find("russyn");
        Assert.NotNull(module);
        Assert.Equal("russyn-new.sb", Path.GetFileName(module!.Path));
        Assert.Equal(new[] { "russyn" }, services.Catalog.Modules.Select(m => m.Id).ToArray());
        var trash = Path.Combine(dataDir, ModuleImporter.TrashFolder);
        Assert.True(Directory.Exists(trash));
        Assert.Single(Directory.EnumerateFiles(trash));
        Assert.Contains("russyn.sb", Directory.EnumerateFiles(trash).Single());
        Assert.False(File.Exists(Path.Combine(services.ModulesDirectory, "russyn.sb")));
    }

    [Fact]
    public async Task A_file_name_taken_by_another_module_is_not_overwritten()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("engbsb.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        var source = CopyInto(dataDir, "russyn.sb", "engbsb.sb");

        using var services = AppServices.Create(dataDir, userDataPath);
        string occupied = Path.Combine(services.ModulesDirectory, "engbsb.sb");
        long before = new FileInfo(occupied).Length;
        var result = await ModuleImporter.ImportFileAsync(services, source);
        Assert.False(result.Ok);
        Assert.Contains("another module", result.Message);
        Assert.Equal("engbsb", services.Catalog.Find("engbsb")!.Id);
        Assert.Null(services.Catalog.Find("russyn"));
        Assert.Equal(before, new FileInfo(occupied).Length);
        Assert.False(Directory.Exists(Path.Combine(dataDir, ModuleImporter.TrashFolder)));
    }

    [Theory]
    [InlineData("broken.sbz", "not a module archive at all")]
    [InlineData("broken.sb", "plain text where a SQLite module should be")]
    public async Task A_broken_file_is_reported_and_leaves_nothing_behind(string fileName, string payload)
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        var incoming = Path.Combine(dataDir, "incoming");
        Directory.CreateDirectory(incoming);
        var source = Path.Combine(incoming, fileName);
        File.WriteAllText(source, payload);

        using var services = AppServices.Create(dataDir, userDataPath);
        var result = await ModuleImporter.ImportFileAsync(services, source);
        Assert.False(result.Ok);
        Assert.NotEqual(string.Empty, result.Message);
        Assert.False(File.Exists(Path.Combine(services.ModulesDirectory, fileName)));
        Assert.Equal(new[] { "russyn" }, services.Catalog.Modules.Select(m => m.Id).ToArray());
        Assert.Equal(payload, File.ReadAllText(source));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(dataDir, ModuleImporter.InboxFolder)));
    }

    [Theory]
    [InlineData("", "readable module")]
    [InlineData(" ", "meta.id")]
    public async Task A_module_with_an_empty_meta_id_is_refused_before_anything_moves(string idValue, string expected)
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        var source = CopyInto(dataDir, "russyn.sb", "nameless.sb");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
               {
                   DataSource = source,
                   Pooling = false,
               }.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value=@value WHERE key='id'";
            command.Parameters.AddWithValue("@value", idValue);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        using var services = AppServices.Create(dataDir, userDataPath);
        var result = await ModuleImporter.ImportFileAsync(services, source);
        Assert.False(result.Ok);
        Assert.Contains(expected, result.Message);
        Assert.False(File.Exists(Path.Combine(services.ModulesDirectory, "nameless.sb")));
        Assert.Equal(new[] { "russyn" }, services.Catalog.Modules.Select(m => m.Id).ToArray());
        Assert.Equal(new[] { "russyn.sb" }, Directory.EnumerateFiles(services.ModulesDirectory)
            .Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.False(Directory.Exists(Path.Combine(dataDir, ModuleImporter.TrashFolder)));
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task A_non_module_extension_is_refused()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var source = CopyInto(dataDir, "engbsb.sbz", "engbsb.zip");
        using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));
        var result = await ModuleImporter.ImportFileAsync(services, source);
        Assert.False(result.Ok);
        Assert.Contains(".sb", result.Message);
        Assert.False(File.Exists(Path.Combine(services.ModulesDirectory, "engbsb.zip")));
    }

    [Fact]
    public async Task Import_re_links_the_records_of_the_installed_module()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using (var userData = UserData.Open(userDataPath))
        {
            userData.AddEx(UserKind.Note, "engbsb", BookCode.Create("GEN"), 1, 1, "note", "", new UserBind());
        }
        var source = CopyInto(dataDir, "engbsb.sbz", "engbsb.sbz");
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            var result = await ModuleImporter.ImportFileAsync(services, source);
            Assert.True(result.Ok, result.Message);
        }
        using (var userData = UserData.Open(userDataPath))
        {
            var entry = userData.Entries(UserKind.Note).Single(e => e.Module == "engbsb");
            Assert.NotEqual(string.Empty, entry.Vrs);
            Assert.NotEqual(string.Empty, entry.ModuleVer);
            Assert.NotEqual(string.Empty, entry.Context);
        }
    }

    [Fact]
    public async Task A_failing_relink_after_the_move_is_reported_and_leaves_the_module_installed()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var source = CopyInto(dataDir, "engbsb.sbz", "engbsb.sbz");
        var steps = new ModuleImporter.ModuleImportSteps(
            static services => services.RescanCatalog(),
            static _ => throw new InvalidOperationException("userdata lock"));
        using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));
        var result = await ModuleImporter.ImportFileAsync(services, source, steps);
        Assert.False(result.Ok);
        Assert.Contains("engbsb.sbz", result.Message);
        Assert.Contains("installed", result.Message);
        Assert.Contains("relink failed", result.Message);
        Assert.Contains("userdata lock", result.Message);
        Assert.True(File.Exists(Path.Combine(services.ModulesDirectory, "engbsb.sbz")));
        Assert.NotNull(services.Catalog.Find("engbsb"));
    }

    [Fact]
    public async Task A_failing_rescan_after_the_move_is_reported_and_leaves_the_module_installed()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb");
        var source = CopyInto(dataDir, "engbsb.sbz", "engbsb.sbz");
        var steps = new ModuleImporter.ModuleImportSteps(
            static _ => throw new InvalidOperationException("scan failed"),
            static services => services.RelinkEntries());
        using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));
        var result = await ModuleImporter.ImportFileAsync(services, source, steps);
        Assert.False(result.Ok);
        Assert.Contains("installed", result.Message);
        Assert.Contains("rescan failed", result.Message);
        Assert.Contains("scan failed", result.Message);
        Assert.True(File.Exists(Path.Combine(services.ModulesDirectory, "engbsb.sbz")));
    }

    [Fact]
    public async Task Importing_over_duplicate_files_of_the_same_id_retires_every_copy()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        Directory.CreateDirectory(modulesDir);
        var real = RealModule("russyn.sb");
        File.Copy(real, Path.Combine(modulesDir, "aaa-old.sb"));
        File.Copy(real, Path.Combine(modulesDir, "mmm-old.sb"));
        var source = CopyInto(dataDir, "russyn.sb", "zzz-new.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");

        using var services = AppServices.Create(dataDir, userDataPath);
        Assert.Equal("aaa-old.sb", Path.GetFileName(services.Catalog.Find("russyn")!.Path));
        var result = await ModuleImporter.ImportFileAsync(services, source);
        Assert.True(result.Ok, result.Message);
        Assert.Equal("russyn", result.ModuleId);
        Assert.True(result.Replaced);
        Assert.Equal("zzz-new.sb", Path.GetFileName(services.Catalog.Find("russyn")!.Path));
        Assert.Equal(new[] { "zzz-new.sb" }, Directory.EnumerateFiles(modulesDir)
            .Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        var trash = Directory.EnumerateFiles(Path.Combine(dataDir, ModuleImporter.TrashFolder))
            .Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, trash.Length);
        Assert.Contains(trash, n => n!.StartsWith("aaa-old.sb.", StringComparison.Ordinal));
        Assert.Contains(trash, n => n!.StartsWith("mmm-old.sb.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_module_shadowed_after_the_rescan_is_reported_honestly()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir();
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        var source = CopyInto(dataDir, "russyn.sb", "zzz-new.sb");
        var steps = new ModuleImporter.ModuleImportSteps(
            services =>
            {
                // A concurrent writer drops another copy of the same id that sorts first.
                File.Copy(source, Path.Combine(services.ModulesDirectory, "aaa-late.sb"), overwrite: true);
                services.RescanCatalog();
            },
            static services => services.RelinkEntries());
        using var services = AppServices.Create(dataDir, userDataPath);
        var result = await ModuleImporter.ImportFileAsync(services, source, steps);
        Assert.False(result.Ok);
        Assert.False(result.Replaced);
        Assert.Contains("installed", result.Message);
        Assert.Contains("aaa-late.sb", result.Message);
        Assert.Contains("installed-but-shadowed", result.Message);
        Assert.True(File.Exists(Path.Combine(services.ModulesDirectory, "zzz-new.sb")));
        Assert.Equal("aaa-late.sb", Path.GetFileName(services.Catalog.Find("russyn")!.Path));
    }
}
