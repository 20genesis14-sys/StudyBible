using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace StudyBible.App;

/// <summary>Chapter coordinates inside whichever modules the data source binds.</summary>
public sealed record ChapterRef(string Book, int Chapter)
{
    public override string ToString() => Book + " " + Chapter;
}

/// <summary>
/// A data layer of the reading pane: a stable typeId plus declarative data needs.
/// Needs are primitive keys ("xrefs", "compare-verses") that the data source resolves;
/// the layer never queries per verse itself.
/// </summary>
public interface IChapterLayer
{
    string TypeId { get; }

    /// <summary>Primitive data needs for one chapter (usually one; a layer may need several).</summary>
    IReadOnlyList<string> NeedsData(ChapterRef chapter);
}

/// <summary>Cross-reference layer over a shared xref-set module (ADR 0023, keys book/chapter/verse, block=0).</summary>
public sealed class XrefsLayer : IChapterLayer
{
    public const string NeedXrefs = "xrefs";
    public string TypeId => "layer.xrefs";
    public IReadOnlyList<string> NeedsData(ChapterRef chapter) => new[] { NeedXrefs };
}

/// <summary>Parallel-translation layer: verse texts of the same chapter in a second Bible module.</summary>
public sealed class CompareLayer : IChapterLayer
{
    public const string NeedVerses = "compare-verses";
    public string TypeId => "layer.compare";
    public IReadOnlyList<string> NeedsData(ChapterRef chapter) => new[] { NeedVerses };
}

/// <summary>
/// Data-source primitive: one batched chapter-level read per need kind. One call is one
/// query unit regardless of verse count — the pipeline batches needs, never loops verses.
/// </summary>
public interface IChapterDataSource
{
    Task<object?> ReadAsync(string needKind, ChapterRef chapter, CancellationToken ct);
}

/// <summary>Loaded chapter data: layer typeId → (need kind → payload), plus the batch size.</summary>
public sealed class ChapterData
{
    public ChapterData(ChapterRef chapter, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> layers, int queryCount)
    {
        Chapter = chapter;
        Layers = layers;
        QueryCount = queryCount;
    }

    public ChapterRef Chapter { get; }
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Layers { get; }

    /// <summary>Distinct needs executed for this chapter — one batched read each.</summary>
    public int QueryCount { get; }
}

/// <summary>
/// Chapter data pipeline (arch doc §5.3): collects the needsData declarations of the
/// active layers into ONE batch per chapter — each distinct need is read exactly once
/// per chapter no matter how many verses it has — and distributes the results back to
/// the layers. TypeIds unknown to the registry are soft-skipped. Cancellation is
/// cooperative between need reads; a cancelled batch is never committed by the caller.
/// </summary>
public sealed class ChapterDataPipeline
{
    private readonly ContributionRegistry _registry;
    private readonly Dictionary<string, IChapterLayer> _layers = new(StringComparer.Ordinal);

    public ChapterDataPipeline(ContributionRegistry registry)
    {
        _registry = registry;
    }

    /// <summary>Register a layer implementation under its typeId (also mirrored into the contribution registry).</summary>
    public void RegisterLayer(IChapterLayer layer, IReadOnlyList<string>? requires = null, int order = 0)
    {
        _layers[layer.TypeId] = layer;
        _registry.Register(new Contribution(layer.TypeId, ContributionKind.Layer, requires ?? Array.Empty<string>(), order));
    }

    /// <summary>
    /// Load all layer data for one chapter in a single batch pass. Unknown typeIds in
    /// <paramref name="activeLayerIds"/> are soft-skipped (saved layouts may reference
    /// layers a plugin no longer provides).
    /// </summary>
    public async Task<ChapterData> LoadAsync(
        ChapterRef chapter,
        IReadOnlyList<string> activeLayerIds,
        IChapterDataSource source,
        CancellationToken ct)
    {
        // 1. Resolve active layers; soft-skip unknown typeIds.
        var active = new List<IChapterLayer>();
        foreach (var id in activeLayerIds)
        {
            if (_layers.TryGetValue(id, out var layer))
            {
                active.Add(layer);
            }
            // Unknown typeId: soft-skip, no throw — forward/backward compatibility of layouts.
        }

        // 2. Collect needsData of all active layers into one batch (distinct need keys).
        var needsByLayer = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var distinctNeeds = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var layer in active)
        {
            var needs = layer.NeedsData(chapter);
            needsByLayer[layer.TypeId] = needs;
            foreach (var need in needs)
            {
                if (seen.Add(need))
                {
                    distinctNeeds.Add(need);
                }
            }
        }

        // 3. Execute the batch: ONE read per distinct need per chapter. Cancellation is
        // honored between reads, so a stale navigation aborts the batch mid-pass.
        var results = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var need in distinctNeeds)
        {
            ct.ThrowIfCancellationRequested();
            results[need] = await source.ReadAsync(need, chapter, ct).ConfigureAwait(false);
        }

        // 4. Distribute results back to the layers that declared them.
        var layers = new Dictionary<string, IReadOnlyDictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var layer in active)
        {
            var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var need in needsByLayer[layer.TypeId])
            {
                payload[need] = results.TryGetValue(need, out var value) ? value : null;
            }
            layers[layer.TypeId] = payload;
        }
        return new ChapterData(chapter, layers, distinctNeeds.Count);
    }
}

/// <summary>
/// Navigation driver with stale-request cancellation: every navigation cancels the
/// previous chapter's batch. A cancelled load either dies mid-batch (counted in
/// <see cref="Cancelled"/>) or finishes too late and its results are discarded without
/// touching current state (counted in <see cref="Discarded"/>). Counters exist so tests
/// and diagnostics can prove the fact of cancellation, not just the final state.
/// </summary>
public sealed class ChapterNavigationLoader
{
    private readonly ChapterDataPipeline _pipeline;
    private readonly IChapterDataSource _source;
    private readonly IReadOnlyList<string> _activeLayers;
    private CancellationTokenSource? _current;

    public ChapterNavigationLoader(ChapterDataPipeline pipeline, IChapterDataSource source, IReadOnlyList<string> activeLayers)
    {
        _pipeline = pipeline;
        _source = source;
        _activeLayers = activeLayers;
    }

    // Settled batches finish on thread-pool continuations that run in parallel,
    // so every counter is mutated with Interlocked and read with Volatile — plain
    // int++ here loses increments under concurrent cancellation (lost update).
    private int _started;
    private int _completed;
    private int _cancelled;
    private int _discarded;

    public ChapterData? Data { get; private set; }
    public int Started => Volatile.Read(ref _started);
    public int Completed => Volatile.Read(ref _completed);
    public int Cancelled => Volatile.Read(ref _cancelled);
    public int Discarded => Volatile.Read(ref _discarded);

    /// <summary>
    /// Navigate to a chapter. The previous batch is cancelled first; the returned task
    /// completes when THIS navigation settles (loaded, cancelled or discarded).
    /// </summary>
    public Task NavigateAsync(ChapterRef chapter)
    {
        _current?.Cancel();
        _current?.Dispose();
        var cts = new CancellationTokenSource();
        _current = cts;
        var ct = cts.Token;
        Interlocked.Increment(ref _started);
        return LoadAndCommitAsync(chapter, cts, ct);
    }

    private async Task LoadAndCommitAsync(ChapterRef chapter, CancellationTokenSource cts, CancellationToken ct)
    {
        try
        {
            var data = await _pipeline.LoadAsync(chapter, _activeLayers, _source, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
            {
                // Finished too late: a newer navigation owns the state — drop the stale batch.
                Interlocked.Increment(ref _discarded);
            }
            else
            {
                Data = data;
                Interlocked.Increment(ref _completed);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Interlocked.Increment(ref _cancelled);
        }
    }
}
