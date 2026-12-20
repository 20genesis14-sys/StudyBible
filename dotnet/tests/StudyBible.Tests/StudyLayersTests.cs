using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Study layers of Stage 3 M5 over real modules: the Parallels tab picks a bible module that is
/// not the one being read, the "compare-verses" need answers with that module's verse texts and
/// the "xrefs" need answers with the shared consensus layer merged into the versification of
/// the translation being read — both through one batched pipeline load per chapter.
/// </summary>
public class StudyLayersTests
{
    private static (string DataDir, string UserDataPath) NewDataRoot(params string[] modules)
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        foreach (var module in modules)
        {
            AwAuiTestData.LinkModule(modulesDir, module);
        }
        return (dataDir, Path.Combine(dataDir, "userdata.db"));
    }

    [Fact]
    public void The_xref_module_is_the_configured_one_or_the_consensus_layer()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, _) = NewDataRoot("russyn.sb", "xrefs-consensus.sbz", "openbible-xrefs.sb");
        var catalog = ModuleCatalog.Scan(Path.Combine(dataDir, "modules"));

        Assert.Equal("openbible-xrefs", StudyModules.XrefModuleId(catalog, "openbible-xrefs"));
        Assert.Equal("xrefs-consensus", StudyModules.XrefModuleId(catalog, string.Empty));
        Assert.Equal("xrefs-consensus", StudyModules.XrefModuleId(catalog, "no-such-module"));

        var (withoutConsensus, _) = NewDataRoot("russyn.sb");
        var none = ModuleCatalog.Scan(Path.Combine(withoutConsensus, "modules"));
        Assert.Null(StudyModules.XrefModuleId(none, string.Empty));
        Assert.Null(StudyModules.XrefModuleId(none, "no-such-module"));
    }

    [Fact]
    public void Parallel_candidates_are_the_other_bible_modules_only()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, _) = NewDataRoot("russyn.sb", "engbsb.sb", "xrefs-consensus.sbz", "nwtsty-ru.sbz");
        var catalog = ModuleCatalog.Scan(Path.Combine(dataDir, "modules"));
        var reading = catalog.Find("russyn")!.Id;

        var candidates = StudyModules.ParallelCandidates(catalog, reading);
        var ids = candidates.Select(c => c.Id).ToList();
        Assert.Contains("engbsb", ids);
        Assert.Contains("nwtsty-ru", ids);
        Assert.DoesNotContain("russyn", ids);
        Assert.DoesNotContain("xrefs-consensus", ids);
        Assert.All(candidates, c => Assert.Equal(ReaderShell.BibleKind, c.Kind));

        // The pick survives while it is still installed and falls back to the first candidate.
        Assert.Equal("engbsb", StudyModules.ParallelModuleId(catalog, reading, "engbsb"));
        Assert.Equal(ids[0], StudyModules.ParallelModuleId(catalog, reading, "no-such-module"));
        Assert.Equal(ids[0], StudyModules.ParallelModuleId(catalog, reading, string.Empty));
    }

    [Fact]
    public async Task Compare_need_reads_the_parallel_translation_and_xrefs_the_consensus_merge()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, _) = NewDataRoot("russyn.sb", "engbsb.sb", "xrefs-consensus.sbz");
        var catalog = ModuleCatalog.Scan(Path.Combine(dataDir, "modules"));
        var versification = catalog.Find("russyn")!.Versification;
        using var source = new StudyChapterDataSource(catalog, "xrefs-consensus", "engbsb", versification);

        var chapter = new ChapterRef("GEN", 1);
        var verses = await source.ReadAsync(CompareLayer.NeedVerses, chapter, CancellationToken.None)
            as IReadOnlyDictionary<ushort, string>;
        Assert.NotNull(verses);
        Assert.Equal(31, verses!.Count);
        Assert.Contains("In the beginning God created", verses[1]);

        var xrefs = await source.ReadAsync(XrefsLayer.NeedXrefs, chapter, CancellationToken.None)
            as IReadOnlyList<(ushort Verse, string Text)>;
        Assert.NotNull(xrefs);
        Assert.NotEmpty(xrefs!);
        var genesis1 = xrefs!.First(x => x.Verse == 1).Text;
        Assert.Contains("Heb 11:3", genesis1);
        Assert.Contains("; ", genesis1);

        // An unknown need and a missing module answer null instead of throwing.
        Assert.Null(await source.ReadAsync("no-such-need", chapter, CancellationToken.None));
        using var noParallel = new StudyChapterDataSource(catalog, null, null, versification);
        Assert.Null(await noParallel.ReadAsync(CompareLayer.NeedVerses, chapter, CancellationToken.None));
        Assert.Null(await noParallel.ReadAsync(XrefsLayer.NeedXrefs, chapter, CancellationToken.None));
    }

    [Fact]
    public async Task The_study_panel_batch_lays_both_layers_out_by_verse()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb", "engbsb.sb", "xrefs-consensus.sbz");
        using var services = AppServices.Create(dataDir, userDataPath);
        string reading = services.ReadingModuleId!;
        var catalog = services.Catalog;
        using var source = new StudyChapterDataSource(catalog,
            StudyModules.XrefModuleId(catalog, services.Settings.XrefModule),
            StudyModules.ParallelModuleId(catalog, reading, "engbsb"),
            catalog.Find(reading)!.Versification);

        var data = await services.Pipeline.LoadAsync(new ChapterRef("GEN", 1), StudyLayerIds.Panel, source,
            CancellationToken.None);

        // One batched read per distinct need of the two layers.
        Assert.Equal(2, data.QueryCount);
        Assert.True(data.Layers.ContainsKey(LayerIds.Xrefs));
        Assert.True(data.Layers.ContainsKey(LayerIds.Compare));
        Assert.Contains("In the beginning", StudyParallels.VerseOf(data, 1));
        Assert.Contains("Heb 11:3", StudyParallels.XrefsOf(data, 1));
        Assert.Equal(string.Empty, StudyParallels.VerseOf(data, 200));
        Assert.Equal(string.Empty, StudyParallels.XrefsOf(data, 200));
        Assert.Empty(StudyParallels.Xrefs(null));
        Assert.Empty(StudyParallels.Verses(null));
    }

    [Fact]
    public async Task A_cancelled_batch_never_reads_the_module()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, _) = NewDataRoot("russyn.sb", "engbsb.sb", "xrefs-consensus.sbz");
        var catalog = ModuleCatalog.Scan(Path.Combine(dataDir, "modules"));
        using var source = new StudyChapterDataSource(catalog, "xrefs-consensus", "engbsb", "rsc");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            source.ReadAsync(CompareLayer.NeedVerses, new ChapterRef("GEN", 1), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            source.ReadAsync(XrefsLayer.NeedXrefs, new ChapterRef("GEN", 1), cts.Token));
    }
}
