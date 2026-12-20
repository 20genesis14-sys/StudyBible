using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Layer typeIds of the Study panel batch (Stage 3 M5). The reading feed itself loads the
/// "chapter" layer through <see cref="ReaderShellState.NavigationLoader"/>; the panel adds the
/// cross-reference and parallel-translation layers on top, one batched read per need.
/// </summary>
public static class StudyLayerIds
{
    /// <summary>The two layers the Study panel reads, in registration order.</summary>
    public static IReadOnlyList<string> Panel { get; } = new[] { LayerIds.Xrefs, LayerIds.Compare };

    /// <summary>Id of the shared cross-reference layer module the panel falls back to.</summary>
    public const string ConsensusModuleId = "xrefs-consensus";
}

/// <summary>
/// Module picks of the Study panel (Stage 3 M5): which module answers the "xrefs" need and
/// which translations the Parallels tab offers. Pure catalog reads, so the picks are pinned by
/// tests without a screen.
/// </summary>
public static class StudyModules
{
    /// <summary>
    /// Cross-reference module: the one the reader settings name when the catalog has it,
    /// otherwise the shared consensus layer module when it is installed, otherwise none.
    /// </summary>
    public static string? XrefModuleId(ModuleCatalog catalog, string? configured)
    {
        if (catalog is null)
        {
            return null;
        }
        var trimmed = configured?.Trim() ?? string.Empty;
        if (trimmed.Length > 0 && catalog.Find(trimmed) is not null)
        {
            return trimmed;
        }
        return catalog.Find(StudyLayerIds.ConsensusModuleId) is null ? null : StudyLayerIds.ConsensusModuleId;
    }

    /// <summary>Installed translations a verse can be compared against: every bible module but the one being read.</summary>
    public static IReadOnlyList<CatalogModule> ParallelCandidates(ModuleCatalog catalog, string? readingModuleId)
    {
        var list = new List<CatalogModule>();
        if (catalog is null)
        {
            return list;
        }
        foreach (var module in catalog.Modules)
        {
            if (!string.Equals(module.Kind, ReaderShell.BibleKind, StringComparison.Ordinal) || module.Books.Count == 0)
            {
                continue;
            }
            if (string.Equals(module.Id, readingModuleId, StringComparison.Ordinal))
            {
                continue;
            }
            list.Add(module);
        }
        return list;
    }

    /// <summary>The picked parallel module when it is still a candidate, otherwise the first candidate.</summary>
    public static string? ParallelModuleId(ModuleCatalog catalog, string? readingModuleId, string? selected)
    {
        var candidates = ParallelCandidates(catalog, readingModuleId);
        if (candidates.Count == 0)
        {
            return null;
        }
        foreach (var module in candidates)
        {
            if (string.Equals(module.Id, selected, StringComparison.Ordinal))
            {
                return module.Id;
            }
        }
        return candidates[0].Id;
    }
}

/// <summary>
/// Chapter data source of the Study panel (Stage 3 M5): answers the two needs the panel
/// declares over real module files — "xrefs" through
/// <see cref="XrefReader.MergeLayerXrefs"/> (the shared cross-reference layer merged into the
/// versification of the translation being read, exactly as the Stage 2 consensus layers do)
/// and "compare-verses" through <see cref="ModuleReader.ReadRawVerseTexts"/> of the parallel
/// translation. Both reads are one SQL query per chapter and run on a thread-pool thread,
/// serialized by a gate because one <see cref="ModuleReader"/> wraps one SQLite connection.
/// Two invariants hold under concurrent reads and a Dispose on another thread (the same lease
/// pattern as <see cref="ModuleChapterDataSource"/>): the module readers open lazily inside the
/// gate, so a racing first read never opens a second connection, and <see cref="Dispose"/>
/// refuses new reads at once while closing the readers and the gate only after every read
/// already leased has finished.
/// </summary>
public sealed class StudyChapterDataSource : IChapterDataSource, IDisposable
{
    private readonly ModuleCatalog _catalog;
    private readonly string? _xrefModuleId;
    private readonly string? _parallelModuleId;
    private readonly string _versification;
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ModuleReader? _xrefs;
    private ModuleReader? _parallel;
    private int _leases;
    private int _readersOpened;
    private bool _retired;
    private volatile bool _disposed;

    public StudyChapterDataSource(ModuleCatalog catalog, string? xrefModuleId, string? parallelModuleId, string versification)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _xrefModuleId = xrefModuleId;
        _parallelModuleId = parallelModuleId;
        _versification = versification ?? string.Empty;
    }

    /// <summary>Reads currently leased by this source (running or queued on the gate).</summary>
    public int InFlight
    {
        get
        {
            lock (_stateGate)
            {
                return _leases;
            }
        }
    }

    /// <summary>Module readers opened lazily so far: at most one per need, opened under the gate.</summary>
    public int ReadersOpened => Volatile.Read(ref _readersOpened);

    public async Task<object?> ReadAsync(string needKind, ChapterRef chapter, CancellationToken ct)
    {
        if (!TryBegin())
        {
            return null;
        }
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                switch (needKind)
                {
                    case XrefsLayer.NeedXrefs:
                        return ReadXrefs(chapter, ct);
                    case CompareLayer.NeedVerses:
                        return ReadParallel(chapter, ct);
                    default:
                        return (object?)null;
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            End();
        }
    }

    private object? ReadXrefs(ChapterRef chapter, CancellationToken ct)
    {
        _gate.Wait(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var reader = _xrefs ??= Open(_xrefModuleId);
            if (reader is null)
            {
                return null;
            }
            return XrefReader.MergeLayerXrefs(reader, _versification, chapter.Book, checked((ushort)chapter.Chapter));
        }
        finally
        {
            _gate.Release();
        }
    }

    private object? ReadParallel(ChapterRef chapter, CancellationToken ct)
    {
        _gate.Wait(ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var reader = _parallel ??= Open(_parallelModuleId);
            if (reader is null)
            {
                return null;
            }
            return reader.ReadRawVerseTexts(chapter.Book, checked((ushort)chapter.Chapter));
        }
        finally
        {
            _gate.Release();
        }
    }

    private ModuleReader? Open(string? moduleId)
    {
        if (_disposed || moduleId is null || _catalog.Find(moduleId) is not { } module)
        {
            return null;
        }
        try
        {
            var reader = ModuleReader.Open(module.Path, null);
            Interlocked.Increment(ref _readersOpened);
            return reader;
        }
        catch (Exception e) when (e is ModuleException or System.IO.IOException
            or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Retire the source: no new read starts, and the readers and the gate are released once
    /// every read already leased has finished. Never blocks the caller. Idempotent.
    /// </summary>
    public void Dispose()
    {
        lock (_stateGate)
        {
            _retired = true;
            if (_leases == 0)
            {
                ReleaseLocked();
            }
        }
    }

    private bool TryBegin()
    {
        lock (_stateGate)
        {
            if (_retired)
            {
                return false;
            }
            _leases++;
            return true;
        }
    }

    private void End()
    {
        lock (_stateGate)
        {
            _leases--;
            if (_retired && _leases == 0)
            {
                ReleaseLocked();
            }
        }
    }

    private void ReleaseLocked()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _xrefs?.Dispose();
        _parallel?.Dispose();
        _xrefs = null;
        _parallel = null;
        _gate.Dispose();
    }
}

/// <summary>
/// Reads the Study panel payloads back out of a <see cref="ChapterData"/> batch (Stage 3 M5):
/// the parallel verse texts of the "compare-verses" need and the merged cross references of
/// the "xrefs" need, both keyed by the verse of the chapter being read.
/// </summary>
public static class StudyParallels
{
    /// <summary>Parallel verse texts of the compare layer, empty when the batch carried none.</summary>
    public static IReadOnlyDictionary<ushort, string> Verses(ChapterData? data)
    {
        if (Payload(data, LayerIds.Compare, CompareLayer.NeedVerses) is IReadOnlyDictionary<ushort, string> verses)
        {
            return verses;
        }
        return new Dictionary<ushort, string>();
    }

    /// <summary>Merged cross references of the xrefs layer as (verse, "Gen 1:1; Job 38:7") pairs.</summary>
    public static IReadOnlyList<(ushort Verse, string Text)> Xrefs(ChapterData? data)
    {
        if (Payload(data, LayerIds.Xrefs, XrefsLayer.NeedXrefs) is IReadOnlyList<(ushort Verse, string Text)> xrefs)
        {
            return xrefs;
        }
        return Array.Empty<(ushort, string)>();
    }

    /// <summary>Cross references of one verse, empty when the consensus layer has none.</summary>
    public static string XrefsOf(ChapterData? data, ushort verse)
    {
        foreach (var (number, text) in Xrefs(data))
        {
            if (number == verse)
            {
                return text;
            }
        }
        return string.Empty;
    }

    /// <summary>Parallel verse text of one verse, empty when the parallel module has none.</summary>
    public static string VerseOf(ChapterData? data, ushort verse) =>
        Verses(data).TryGetValue(verse, out var text) ? text : string.Empty;

    private static object? Payload(ChapterData? data, string layerId, string need)
    {
        if (data is null || !data.Layers.TryGetValue(layerId, out var layers))
        {
            return null;
        }
        return layers.TryGetValue(need, out var payload) ? payload : null;
    }
}
