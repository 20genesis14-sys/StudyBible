using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Composition root of the reader UI (Stage 3 M2): typed settings, module catalog, chapter
/// data source, text shaper and the data paths — assembled once in <see cref="Create"/> with
/// explicit new-instances only (no DI container, no reflection: NativeAOT safe). Screens read
/// state and call <see cref="LoadChapterAsync"/>; every layer the settings enable is wired
/// here, so they never build readers or touch UserData keys themselves.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly UserData _userData;
    private readonly string? _cacheDirectory;
    private readonly string? _requestedReadingModuleId;
    private ModuleChapterDataSource _chapterSource;
    private bool _sourceBuilt;
    private bool _disposed;

    private AppServices(
        string dataDirectory,
        string userDataPath,
        UserData userData,
        ReaderSettingsStore settingsStore,
        ModuleCatalog catalog,
        ITextShaper shaper,
        string? cacheDirectory,
        string? requestedReadingModuleId)
    {
        DataDirectory = dataDirectory;
        UserDataPath = userDataPath;
        ModulesDirectory = AppPaths.ModulesDirectory(dataDirectory);
        _userData = userData;
        _cacheDirectory = cacheDirectory;
        _requestedReadingModuleId = requestedReadingModuleId;
        SettingsStore = settingsStore;
        Catalog = catalog;
        Shaper = shaper;
        Registry = new ContributionRegistry();
        Pipeline = new ChapterDataPipeline(Registry);
        Pipeline.RegisterLayer(new ChapterLayer(), order: 0);
        Pipeline.RegisterLayer(new XrefsLayer(), order: 10);
        Pipeline.RegisterLayer(new CompareLayer(), order: 20);
        _chapterSource = new ModuleChapterDataSource(null, new ModuleLayerDataSource(null, null));
        SaveOrApply(SettingsStore.Load());
    }

    /// <summary>
    /// Build the whole UI service graph over one data directory: userdata.db (created when
    /// absent), the modules catalog and the chapter source over the chosen reading module.
    /// </summary>
    public static AppServices Create(
        string? dataDirectory = null,
        string? userDataPath = null,
        ITextShaper? shaper = null,
        string? readingModuleId = null)
    {
        var data = AppPaths.DataDirectory(dataDirectory);
        var userDataPathResolved = userDataPath is null
            ? AppPaths.UserDataPath(data)
            : System.IO.Path.GetFullPath(userDataPath);
        var userData = UserData.Open(userDataPathResolved);
        var store = new ReaderSettingsStore(userData);
        var catalog = ModuleCatalog.Scan(AppPaths.ModulesDirectory(data));
        return new AppServices(data, userDataPathResolved, userData, store, catalog,
            shaper ?? new AwAuiTextShaper(), null, readingModuleId);
    }

    public string DataDirectory { get; }
    public string ModulesDirectory { get; }
    public string UserDataPath { get; }
    public ReaderSettingsStore SettingsStore { get; }
    public ModuleCatalog Catalog { get; }

    /// <summary>
    /// Text shaper handed to <see cref="Create"/> unchanged — any ITextShaper is accepted,
    /// null falls back to the AwAUI adapter (<see cref="AwAuiTextShaper"/>).
    /// </summary>
    public ITextShaper Shaper { get; }

    /// <summary>Contribution registry of layers/panes/actions (single registration point).</summary>
    public ContributionRegistry Registry { get; }

    /// <summary>Chapter data pipeline: one batched read per distinct need per chapter.</summary>
    public ChapterDataPipeline Pipeline { get; }

    /// <summary>Current data source: "chapter" over the reading module, xrefs over the xref module.</summary>
    public IChapterDataSource ChapterSource => _chapterSource;

    /// <summary>Layer typeIds enabled by the current settings, in registration order.</summary>
    public IReadOnlyList<string> ActiveLayerIds { get; private set; } = Array.Empty<string>();

    /// <summary>Snapshot of the stored settings; the UI state reads this.</summary>
    public ReaderSettings Settings { get; private set; } = ReaderSettings.Default;

    /// <summary>Module id the reading flow is read from, null when the catalog is empty.</summary>
    public string? ReadingModuleId { get; private set; }

    /// <summary>Module id the xrefs layer reads from, null when none is selected or present.</summary>
    public string? XrefModuleId { get; private set; }

    /// <summary>
    /// Layer typeIds for a settings snapshot: "chapter" always, then the layers the user
    /// enabled. Layers with no registered implementation yet (footnotes/strong's in this
    /// milestone) are not listed, so the pipeline never queries for them.
    /// </summary>
    public static IReadOnlyList<string> LayerIdsFor(ReaderSettings settings)
    {
        var normalized = (settings ?? ReaderSettings.Default).Normalized();
        var ids = new List<string> { LayerIds.Chapter };
        if (normalized.Layers.Xrefs)
        {
            ids.Add(LayerIds.Xrefs);
        }
        if (normalized.Layers.Compare)
        {
            ids.Add(LayerIds.Compare);
        }
        return ids;
    }

    /// <summary>Persist settings and rewire the source when the chosen modules changed.</summary>
    public void SaveSettings(ReaderSettings settings)
    {
        var normalized = (settings ?? ReaderSettings.Default).Normalized();
        SettingsStore.Save(normalized);
        SaveOrApply(normalized);
    }

    /// <summary>Re-read settings from userdata.db (another process may have written them).</summary>
    public void ReloadSettings() => SaveOrApply(SettingsStore.Load());

    /// <summary>Load one chapter with the layers the current settings enable.</summary>
    public Task<ChapterData> LoadChapterAsync(ChapterRef chapter, CancellationToken ct = default) =>
        Pipeline.LoadAsync(chapter, ActiveLayerIds, ChapterSource, ct);

    /// <summary>Load one chapter with an explicit layer list (a saved layout or a preview).</summary>
    public Task<ChapterData> LoadChapterAsync(ChapterRef chapter, IReadOnlyList<string> layerIds, CancellationToken ct) =>
        Pipeline.LoadAsync(chapter, layerIds, ChapterSource, ct);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _chapterSource.Dispose();
        _userData.Dispose();
    }

    private void SaveOrApply(ReaderSettings settings)
    {
        Settings = settings;
        ActiveLayerIds = LayerIdsFor(settings);
        var readingId = ResolveReadingModuleId(settings);
        var xrefId = settings.XrefModule.Length > 0 && Catalog.Find(settings.XrefModule) is not null
            ? settings.XrefModule
            : null;
        if (_sourceBuilt
            && string.Equals(readingId, ReadingModuleId, StringComparison.Ordinal)
            && string.Equals(xrefId, XrefModuleId, StringComparison.Ordinal))
        {
            return;
        }
        ReadingModuleId = readingId;
        XrefModuleId = xrefId;
        var readingModule = OpenModule(readingId);
        var xrefModule = OpenModule(xrefId);
        var previous = _chapterSource;
        // Swap first, retire after: the old source keeps its readers alive until every
        // load it already started has finished, so an in-flight chapter read on a
        // background thread never sees a disposed connection.
        _chapterSource = new ModuleChapterDataSource(readingModule, new ModuleLayerDataSource(xrefModule, null), () => xrefModule?.Dispose());
        _sourceBuilt = true;
        previous.Dispose();
    }

    private string? ResolveReadingModuleId(ReaderSettings settings)
    {
        if (_requestedReadingModuleId is not null && Catalog.Find(_requestedReadingModuleId) is not null)
        {
            return _requestedReadingModuleId;
        }
        if (Catalog.Find(settings.Position.Module) is not null)
        {
            return settings.Position.Module;
        }
        if (Catalog.Find("russyn") is not null)
        {
            return "russyn";
        }
        return Catalog.Modules.FirstOrDefault()?.Id;
    }

    private ModuleReader? OpenModule(string? id)
    {
        if (id is null || Catalog.Find(id) is not { } module)
        {
            return null;
        }
        return ModuleReader.Open(module.Path, _cacheDirectory);
    }
}

/// <summary>Stable layer typeIds (eternal: saved layouts reference them).</summary>
public static class LayerIds
{
    public const string Chapter = "layer.chapter";
    public const string Xrefs = "layer.xrefs";
    public const string Compare = "layer.compare";
}
