using System;
using System.Collections.Generic;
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
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot();
        ITextShaper shaper = new AwAuiTextShaper();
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
        AwAuiTestData.RequireDataDirectory();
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
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot();
        using var services = AppServices.Create(dataDir, userDataPath);
        var data = await services.LoadChapterAsync(new ChapterRef("GEN", 1), new[] { LayerIds.Chapter }, CancellationToken.None);
        Assert.Equal(1, data.QueryCount);
        Assert.IsType<Chapter>(data.Layers[LayerIds.Chapter][ChapterLayer.NeedChapter]);
    }

    // Oracle state.dart touchSearch/touchDict: hist:search carries the query in context under
    // module "search"/book SRH, hist:dict "{strong}|{word}" under "lexicon"/LEX, chapter/verse 0;
    // a repeat of the same query or strong number replaces the older record instead of duplicating.
    [Fact]
    public void TouchSearchHistory_writes_the_oracle_record_and_dedupes()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot();
        using var services = AppServices.Create(dataDir, userDataPath);

        services.TouchSearchHistory("свет");
        services.TouchSearchHistory("мир");
        services.TouchSearchHistory("свет");
        services.TouchSearchHistory("   ");

        var entries = services.HistoryEntries().Where(e => e.Text == "hist:search").ToList();
        Assert.Equal(2, entries.Count);
        var hit = Assert.Single(entries, e => e.Context == "свет");
        Assert.Equal("search", hit.Module);
        Assert.Equal("SRH", hit.Book);
        Assert.Equal((ushort)0, hit.Chapter);
        Assert.Equal((ushort)0, hit.Verse);
        Assert.Single(entries, e => e.Context == "мир");
    }

    // Oracle state.dart history.touch: one hist record per (module, book, chapter) with the
    // chapter and the opening verse, an empty context; a repeat opening of the same chapter in
    // the same module replaces the older record, the same chapter of another module or book
    // is a separate entry. ReadingHistory surfaces exactly these records, newest first.
    [Fact]
    public void TouchChapterHistory_writes_the_oracle_record_and_dedupes_per_chapter()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot();
        using var services = AppServices.Create(dataDir, userDataPath);

        services.TouchChapterHistory("russyn", "GEN", 1, 3);
        services.TouchChapterHistory("russyn", "GEN", 2, 1);
        services.TouchChapterHistory("russyn", "GEN", 1, 5);
        services.TouchChapterHistory("kjv", "GEN", 1, 1);
        services.TouchChapterHistory("russyn", "", 1, 1);
        services.TouchChapterHistory("russyn", "GEN", 0, 1);

        var entries = services.ReadingHistory(10);
        Assert.Equal(3, entries.Count);
        var hit = Assert.Single(entries, e => e.Module == "russyn" && e.Book == "GEN" && e.Chapter == 1);
        Assert.Equal((ushort)5, hit.Verse);
        Assert.Equal("hist", hit.Text);
        Assert.Equal(string.Empty, hit.Context);
        Assert.Single(entries, e => e.Module == "kjv" && e.Book == "GEN" && e.Chapter == 1);
        Assert.Single(entries, e => e.Book == "GEN" && e.Chapter == 2);
    }

    [Fact]
    public void TouchDictHistory_writes_the_oracle_record_keyed_on_the_strong_number()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot();
        using var services = AppServices.Create(dataDir, userDataPath);

        services.TouchDictHistory("G3056", "λογος");
        services.TouchDictHistory("G3056", "λόγος");
        services.TouchDictHistory("H1234", "דבר");

        var entries = services.HistoryEntries().Where(e => e.Text == "hist:dict").ToList();
        Assert.Equal(2, entries.Count);
        var hit = Assert.Single(entries, e => e.Context == "G3056|λόγος");
        Assert.Equal("lexicon", hit.Module);
        Assert.Equal("LEX", hit.Book);
        Assert.Equal((ushort)0, hit.Chapter);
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
    public void Create_keeps_any_ITextShaper_and_defaults_to_the_awaui_adapter()
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        var custom = new CountingShaper();
        using (var services = AppServices.Create(dataDir, userDataPath, custom))
        {
            Assert.Same(custom, services.Shaper);
            services.Shaper.Shape(0, "слово", ShapeScript.Cyrillic, false);
            Assert.Equal(1, custom.Calls);
        }
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            Assert.IsType<AwAuiTextShaper>(services.Shaper);
        }
    }

    [Fact]
    public async Task Saving_settings_during_running_chapter_loads_never_disposes_a_used_reader()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot();
        using var services = AppServices.Create(dataDir, userDataPath);
        await services.LoadChapterAsync(new ChapterRef("GEN", 1));

        for (var round = 0; round < 40; round++)
        {
            var loads = new List<Task<ChapterData>>();
            for (var i = 0; i < 8; i++)
            {
                loads.Add(services.LoadChapterAsync(new ChapterRef("GEN", (i % 3) + 1)));
            }
            // Module switch on the UI thread while the batch reads run on the thread pool:
            // the old source must retire, not pull readers from under the in-flight reads.
            services.SaveSettings(services.Settings with
            {
                XrefModule = round % 2 == 0 ? "openbible-xrefs" : "russyn",
            });
            var results = await Task.WhenAll(loads);
            Assert.Equal(8, results.Length);
            foreach (var data in results)
            {
                Assert.NotNull(data);
            }
            Assert.Equal(round % 2 == 0 ? "openbible-xrefs" : "russyn", services.XrefModuleId);
        }
        var last = await services.LoadChapterAsync(new ChapterRef("GEN", 10), new[] { LayerIds.Chapter }, CancellationToken.None);
        Assert.IsType<Chapter>(last.Layers[LayerIds.Chapter][ChapterLayer.NeedChapter]);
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

    /// <summary>Minimal ITextShaper that only counts calls: proves Create keeps the instance.</summary>
    private sealed class CountingShaper : ITextShaper
    {
        public int Calls;
        public int UnitsPerEm(uint fontId) => 1000;

        public ShapedWord Shape(uint fontId, string text, ShapeScript script, bool rightToLeft)
        {
            Calls++;
            return new ShapedWord(0, Array.Empty<ShapedGlyph>());
        }
    }
}
