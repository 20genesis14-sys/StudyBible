using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// AppServices composition root: one explicit factory over a data directory, catalog and
/// chapter source wired from the stored settings, layer selection from settings and the
/// shaper handed through unchanged.
/// </summary>
public class AwAuiAppServicesTests
{
    private static (string DataDir, string UserDataPath) NewDataRoot()
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var modules = Path.Combine(dataDir, "modules");
        AwAuiTestData.LinkModule(modules, "russyn.sb");
        AwAuiTestData.LinkModule(modules, "openbible-xrefs.sb");
        return (dataDir, Path.Combine(dataDir, "userdata.db"));
    }

    [Fact]
    public async Task Create_wires_settings_catalog_source_and_shaper()
    {
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
        var (dataDir, userDataPath) = NewDataRoot();
        var shaper = new AwAuiTextShaper();
        using var services = AppServices.Create(dataDir, userDataPath, shaper);

        Assert.Equal(Path.GetFullPath(dataDir), services.DataDirectory);
        Assert.Equal(Path.Combine(Path.GetFullPath(dataDir), "modules"), services.ModulesDirectory);
        Assert.Equal(Path.GetFullPath(userDataPath), services.UserDataPath);
        Assert.Same(shaper, services.Shaper);
        Assert.True(File.Exists(userDataPath));
        Assert.Equal(ReaderSettings.Default, services.Settings);
        Assert.Equal(new[] { LayerIds.Chapter, LayerIds.Xrefs }, services.ActiveLayerIds);
        Assert.Equal("russyn", services.ReadingModuleId);
        Assert.Null(services.XrefModuleId);
        Assert.NotNull(services.Catalog.Find("russyn"));
        Assert.NotNull(services.Registry);
        Assert.NotNull(services.Pipeline);

        var data = await services.LoadChapterAsync(new ChapterRef("GEN", 1));
        Assert.Equal(2, data.QueryCount);
        var chapter = Assert.IsType<Chapter>(data.Layers[LayerIds.Chapter][ChapterLayer.NeedChapter]);
        Assert.NotEmpty(chapter.VerseTexts());
    }

    [Fact]
    public async Task Saving_settings_rewires_layers_and_modules()
    {
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
        var (dataDir, userDataPath) = NewDataRoot();
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal("russyn", services.ReadingModuleId);
            services.SaveSettings(services.Settings with
            {
                Theme = UiTheme.Dark,
                XrefModule = "openbible-xrefs",
                Layers = services.Settings.Layers with { Compare = true },
                Position = new ReadingPosition("russyn", "GEN", 2, 1),
            });
            Assert.Equal(new[] { LayerIds.Chapter, LayerIds.Xrefs, LayerIds.Compare }, services.ActiveLayerIds);
            Assert.Equal("openbible-xrefs", services.XrefModuleId);
            Assert.Equal("russyn", services.ReadingModuleId);

            var data = await services.LoadChapterAsync(new ChapterRef("GEN", 1));
            Assert.Equal(3, data.QueryCount);
            Assert.NotNull(data.Layers[LayerIds.Xrefs][XrefsLayer.NeedXrefs]);
            Assert.IsType<Chapter>(data.Layers[LayerIds.Chapter][ChapterLayer.NeedChapter]);
        }
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal(UiTheme.Dark, services.Settings.Theme);
            Assert.Equal("openbible-xrefs", services.XrefModuleId);
            Assert.Equal("russyn", services.ReadingModuleId);
            Assert.Equal(new ReadingPosition("russyn", "GEN", 2, 1), services.Settings.Position);
        }
    }

    [Fact]
    public async Task Chapter_only_layer_list_loads_without_extra_reads()
    {
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
        var (dataDir, userDataPath) = NewDataRoot();
        using var services = AppServices.Create(dataDir, userDataPath);
        var data = await services.LoadChapterAsync(new ChapterRef("GEN", 1), new[] { LayerIds.Chapter }, CancellationToken.None);
        Assert.Equal(1, data.QueryCount);
        Assert.IsType<Chapter>(data.Layers[LayerIds.Chapter][ChapterLayer.NeedChapter]);
    }

    [Fact]
    public void Layer_ids_follow_the_enabled_layers_only()
    {
        Assert.Equal(new[] { LayerIds.Chapter }, AppServices.LayerIdsFor(new ReaderSettings
        {
            Layers = new ReaderLayerSet(false, false, false, false),
        }));
        // Footnotes and strong's are settings-only in this milestone: no registered layer, no query.
        Assert.Equal(new[] { LayerIds.Chapter }, AppServices.LayerIdsFor(new ReaderSettings
        {
            Layers = new ReaderLayerSet(false, false, true, true),
        }));
        Assert.Equal(new[] { LayerIds.Chapter, LayerIds.Xrefs, LayerIds.Compare }, AppServices.LayerIdsFor(new ReaderSettings
        {
            Layers = new ReaderLayerSet(true, true, true, true),
        }));
    }

    [Fact]
    public void Empty_modules_directory_still_creates_services()
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using var services = AppServices.Create(dataDir, userDataPath);
        Assert.Empty(services.Catalog.Modules);
        Assert.Null(services.ReadingModuleId);
        Assert.Equal(new[] { LayerIds.Chapter, LayerIds.Xrefs }, services.ActiveLayerIds);
    }
}
