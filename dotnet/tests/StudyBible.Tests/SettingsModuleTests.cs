using System;
using System.IO;
using System.Linq;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Settings that drive services of Stage 3 M7: the interlinear originals module pick
/// (docs/OPEN-QUESTIONS.md 102 — a stored id wins over the probe, an unknown id falls back
/// to it, and the pick survives a restart), the module cache budget (saving moduleCacheMb
/// evicts the unpacked cache down to the stored limit), the text-size bounds (the step
/// helper and the clamp keep a value inside 0.5–3.0 so a button at the bound stays there
/// instead of handing Normalized a value it would roll back to the default) and the reading
/// font, the interlinear switch and the parallel module (docs/OPEN-QUESTIONS.md 96, 97, 109).
/// </summary>
public class SettingsModuleTests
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

    [Fact]
    public void Interlinear_module_setting_wins_over_the_probe_and_survives_a_restart()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("int_en.sb", "oshb.sb", "engbsb.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal("int_en", services.InterlinearModuleId);
            Assert.Contains(services.TokenisedModules, m => m.Id == "oshb");
            // engbsb ships an empty tokens table: the picker and the probe must not take it.
            Assert.DoesNotContain(services.TokenisedModules, m => m.Id == "engbsb");
            services.SaveSettings(services.Settings with { InterlinearModule = "engbsb" });
            Assert.Equal("int_en", services.InterlinearModuleId);
            services.SaveSettings(services.Settings with { InterlinearModule = "oshb" });
            Assert.Equal("oshb", services.InterlinearModuleId);
        }
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal("oshb", restarted.Settings.InterlinearModule);
            Assert.Equal("oshb", restarted.InterlinearModuleId);
            restarted.SaveSettings(restarted.Settings with { InterlinearModule = "no-such-module" });
            Assert.Equal("int_en", restarted.InterlinearModuleId);
        }
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal("int_en", restarted.InterlinearModuleId);
        }
    }

    [Fact]
    public void Cache_budget_is_applied_on_save_and_on_module_open()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sbz");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        string cacheDirectory;
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            cacheDirectory = services.CacheDirectory;
            Directory.CreateDirectory(cacheDirectory);
            string cached = Path.Combine(cacheDirectory, "big-0123456789abcdef.sb");
            WriteSizedFile(cached, 150L << 20);
            services.SaveSettings(services.Settings with { ModuleCacheMb = 100 });
            Assert.False(File.Exists(cached));
            Assert.Equal(100L << 20, services.Settings.ModuleCacheBytes);
        }

        // Another writer fills the cache again after the save: the next start opens the
        // modules, and those opens alone trim the cache to the stored budget.
        string stray = WriteSizedFile(Path.Combine(cacheDirectory, "stray-0123456789abcdef.sb"), 150L << 20);
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal(100L << 20, restarted.Settings.ModuleCacheBytes);
            Assert.False(File.Exists(stray));
            Assert.True(CacheBytes(cacheDirectory) <= 100L << 20, CacheBytes(cacheDirectory).ToString());
        }
    }

    private static string WriteSizedFile(string path, long length)
    {
        using var stream = File.Create(path);
        stream.SetLength(length);
        return path;
    }

    private static long CacheBytes(string dir) =>
        Directory.EnumerateFiles(dir).Sum(path => new FileInfo(path).Length);

    [Fact]
    public void Font_scale_steps_and_clamps_stay_inside_the_range()
    {
        Assert.Equal(0.5, ReaderSettings.StepFontScale(0.5, -0.1));
        Assert.Equal(0.5, ReaderSettings.StepFontScale(0.5, -1.0));
        Assert.Equal(3.0, ReaderSettings.StepFontScale(3.0, 0.1));
        Assert.Equal(3.0, ReaderSettings.StepFontScale(3.0, 1.0));
        Assert.Equal(1.2, ReaderSettings.StepFontScale(1.0, 0.2), 6);
        Assert.Equal(2.9, ReaderSettings.StepFontScale(3.0, -0.1), 6);
        Assert.Equal(0.5, ReaderSettings.ClampFontScale(0.4));
        Assert.Equal(3.0, ReaderSettings.ClampFontScale(3.1));
        Assert.Equal(1.0, ReaderSettings.ClampFontScale(double.NaN));
        Assert.Equal(100, ReaderSettings.ClampModuleCacheMb(50));
        Assert.Equal(2000, ReaderSettings.ClampModuleCacheMb(2500));
        Assert.Equal(400, ReaderSettings.ClampModuleCacheMb(400));
    }

    [Fact]
    public void Reading_font_interlinear_and_compare_module_survive_a_restart()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewDataDir("russyn.sb", "engbsb.sb", "int_en.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal("Literata", services.Settings.ReadingFont);
            Assert.False(services.Settings.Interlinear);
            Assert.Equal(string.Empty, services.Settings.CompareModule);
            services.SaveSettings(services.Settings with
            {
                ReadingFont = "Gentium Book Plus",
                Interlinear = true,
                CompareModule = "engbsb",
            });
            Assert.Equal("Gentium Book Plus", services.Settings.ReadingFont);
            Assert.True(services.Settings.Interlinear);
            Assert.Equal("russyn", services.ReadingModuleId);
            Assert.Equal("engbsb", StudyModules.ParallelModuleId(
                services.Catalog, services.ReadingModuleId, services.Settings.CompareModule));
        }
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal("Gentium Book Plus", restarted.Settings.ReadingFont);
            Assert.True(restarted.Settings.Interlinear);
            Assert.Equal("engbsb", restarted.Settings.CompareModule);
            Assert.Equal("engbsb", StudyModules.ParallelModuleId(
                restarted.Catalog, restarted.ReadingModuleId, restarted.Settings.CompareModule));
            // A family this build does not embed rolls back to the default instead of sticking.
            restarted.SaveSettings(restarted.Settings with { ReadingFont = "Noto Serif Hebrew" });
            Assert.Equal("Literata", restarted.Settings.ReadingFont);
            // A stored parallel module that is not a candidate of the translation being read
            // (int_en is an interlinear, not a bible) falls back to the first candidate.
            restarted.SaveSettings(restarted.Settings with { CompareModule = "int_en" });
            Assert.Equal("engbsb", StudyModules.ParallelModuleId(
                restarted.Catalog, restarted.ReadingModuleId, restarted.Settings.CompareModule));
        }
    }

    [Fact]
    public void Font_scale_at_the_bounds_survives_save_and_restart()
    {
        var dataDir = NewDataDir();
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            services.SaveSettings(services.Settings with { FontScale = 0.5 });
            Assert.Equal(0.5, services.Settings.FontScale);
            services.SaveSettings(services.Settings with { FontScale = 3.0 });
            Assert.Equal(3.0, services.Settings.FontScale);
            // Out-of-range values are still rolled back by Normalized; the settings UI clamps
            // before saving (StepFontScale / ReaderSession.SetFontScale), so it never sends one.
            services.SaveSettings(services.Settings with { FontScale = 3.1 });
            Assert.Equal(ReaderSettings.DefaultFontScale, services.Settings.FontScale);
            services.SaveSettings(services.Settings with { FontScale = 0.5 });
            Assert.Equal(0.5, services.Settings.FontScale);
        }
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal(0.5, restarted.Settings.FontScale);
        }
    }
}
