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
/// </summary>
public sealed class ModuleChapterDataSource : IChapterDataSource
{
    private readonly IModuleReader? _readingModule;
    private readonly ModuleLayerDataSource _layers;

    public ModuleChapterDataSource(IModuleReader? readingModule, ModuleLayerDataSource layers)
    {
        _readingModule = readingModule;
        _layers = layers;
    }

    /// <summary>Chapter-level reads executed so far (batch accounting for tests and diagnostics).</summary>
    public int ChapterReads;

    public Task<object?> ReadAsync(string needKind, ChapterRef chapter, CancellationToken ct)
    {
        if (!string.Equals(needKind, ChapterLayer.NeedChapter, StringComparison.Ordinal))
        {
            return _layers.ReadAsync(needKind, chapter, ct);
        }
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref ChapterReads);
            if (_readingModule is null)
            {
                return null;
            }
            return (object?)_readingModule.ReadChapter(chapter.Book, checked((ushort)chapter.Chapter));
        }, ct);
    }
}
