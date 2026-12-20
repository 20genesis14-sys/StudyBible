using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Reading-flow layer of the reader pane: declares the primitive need "chapter" that
/// <see cref="ModuleChapterDataSource"/> answers with the assembled <see cref="Chapter"/>.
/// </summary>
public sealed class ChapterLayer : IChapterLayer
{
    public const string NeedChapter = "chapter";
    public string TypeId => LayerIds.Chapter;
    public IReadOnlyList<string> NeedsData(ChapterRef chapter) => new[] { NeedChapter };
}

/// <summary>
/// Chapter data source of the reader: answers "chapter" from the opened reading module via
/// <see cref="ModuleReader.ReadChapter"/> (one SQL batch per chapter) and forwards every
/// other need (xrefs, compare-verses) to the layer source over real modules. Unknown needs
/// and a missing module yield null, exactly like <see cref="ModuleLayerDataSource"/>.
/// Two invariants hold under concurrent chapter loads and a module switch on the UI thread:
/// reads of one source are serialized (a ModuleReader wraps one SQLite connection, which is
/// not thread-safe), and <see cref="Dispose"/> refuses new reads at once while closing the
/// module handles only after every read already leased has finished — so a settings change
/// never pulls a connection out from under a running load.
/// </summary>
public sealed class ModuleChapterDataSource : IChapterDataSource, IDisposable
{
    private readonly IModuleReader? _readingModule;
    private readonly ModuleLayerDataSource _layers;
    private readonly Action? _releaseLayers;
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private int _leases;
    private bool _retired;
    private bool _disposed;

    public ModuleChapterDataSource(IModuleReader? readingModule, ModuleLayerDataSource layers, Action? releaseLayers = null)
    {
        _readingModule = readingModule;
        _layers = layers;
        _releaseLayers = releaseLayers;
    }

    /// <summary>Chapter-level reads executed so far (batch accounting for tests and diagnostics).</summary>
    public int ChapterReads;

    /// <summary>Reads currently leased by this source (running or queued on the read gate).</summary>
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

    public async Task<object?> ReadAsync(string needKind, ChapterRef chapter, CancellationToken ct)
    {
        if (!TryBegin())
        {
            return null;
        }
        try
        {
            await _readGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!string.Equals(needKind, ChapterLayer.NeedChapter, StringComparison.Ordinal))
                {
                    return await _layers.ReadAsync(needKind, chapter, ct).ConfigureAwait(false);
                }
                return await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    Interlocked.Increment(ref ChapterReads);
                    if (_readingModule is null)
                    {
                        return null;
                    }
                    return (object?)_readingModule.ReadChapter(chapter.Book, checked((ushort)chapter.Chapter));
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                _readGate.Release();
            }
        }
        finally
        {
            End();
        }
    }

    /// <summary>
    /// Retire the source: no new read starts, and the module handles are released once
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
        _readingModule?.Dispose();
        _releaseLayers?.Invoke();
    }
}
