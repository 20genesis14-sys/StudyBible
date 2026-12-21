using System;
using System.IO;
using System.Linq;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Settings that drive services of Stage 3 M7: the interlinear originals module pick
/// (docs/OPEN-QUESTIONS.md 102 — a stored id wins over the probe, an unknown id falls back
/// to it, and the pick survives a restart) and the module cache budget (saving moduleCacheMb
/// evicts the unpacked cache down to the stored limit).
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
    public void Saving_the_cache_budget_evicts_the_unpacked_cache_down_to_it()
    {
        var dataDir = NewDataDir();
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using var services = AppServices.Create(dataDir, userDataPath);
        Directory.CreateDirectory(services.CacheDirectory);
        string cached = Path.Combine(services.CacheDirectory, "big-0123456789abcdef.sb");
        using (var stream = File.Create(cached))
        {
            stream.SetLength(150L << 20);
        }

        services.SaveSettings(services.Settings with { ModuleCacheMb = 100 });
        Assert.False(File.Exists(cached));
        Assert.Equal(100L << 20, services.Settings.ModuleCacheBytes);

        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal(100L << 20, restarted.Settings.ModuleCacheBytes);
        }
    }
}
