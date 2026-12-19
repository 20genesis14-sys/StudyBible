using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.Data;

namespace StudyBible.App;

/// <summary>
/// Chapter data source over real opened modules: "xrefs" reads the shared xref-set of a
/// layer module (ModuleReader.ReadXrefs, one SQL query per chapter), "compare-verses"
/// reads the verse texts of a parallel Bible (one SQL query per chapter). SQLite reads
/// are synchronous and fast (~ms), so they run on a thread-pool thread and cancellation
/// applies between need reads; <paramref name="perNeedDelay"/> exists only for the
/// cancellation demo harness, never for production paths.
/// </summary>
public sealed class ModuleLayerDataSource : IChapterDataSource
{
    private readonly ModuleReader? _xrefsModule;
    private readonly ModuleReader? _compareModule;
    private readonly int _perNeedDelay;

    public ModuleLayerDataSource(ModuleReader? xrefsModule, ModuleReader? compareModule, int perNeedDelay = 0)
    {
        _xrefsModule = xrefsModule;
        _compareModule = compareModule;
        _perNeedDelay = perNeedDelay;
    }

    /// <summary>Count of executed chapter-level reads (batch accounting for tests/demo).</summary>
    public int ReadsExecuted;

    public async Task<object?> ReadAsync(string needKind, ChapterRef chapter, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (_perNeedDelay > 0)
            {
                // Demo harness only: stretches the batch so fast navigation observably
                // cancels it mid-pass. Honors the token — this is where stale loads die.
                var deadline = Environment.TickCount64 + _perNeedDelay;
                while (Environment.TickCount64 < deadline)
                {
                    ct.ThrowIfCancellationRequested();
                    Thread.Sleep(1);
                }
            }
            Interlocked.Increment(ref ReadsExecuted);
            switch (needKind)
            {
                case XrefsLayer.NeedXrefs when _xrefsModule != null:
                    return (object?)_xrefsModule.ReadXrefs(chapter.Book, checked((ushort)chapter.Chapter));
                case CompareLayer.NeedVerses when _compareModule != null:
                    return (object?)_compareModule.ReadRawVerseTexts(chapter.Book, checked((ushort)chapter.Chapter));
                default:
                    return null;
            }
        }, ct).ConfigureAwait(false);
    }
}
