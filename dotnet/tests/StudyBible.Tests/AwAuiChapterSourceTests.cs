using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Chapter loading for the UI: the "chapter" need of ModuleChapterDataSource over a real
/// module compared with a direct ModuleReader.ReadChapter, the batched pipeline around it,
/// order-independent read totals across layers, and the chapter-load timing measurement.
/// </summary>
public class AwAuiChapterSourceTests
{
    private static string ReadingModulePath()
    {
        AwAuiTestData.RequireDataDirectory();
        return AwAuiTestData.ModuleFile("russyn.sb")
            ?? throw new Xunit.Sdk.XunitException(AwAuiTestData.MissingMessage + " (module russyn.sb)");
    }

    private static string VerseSignature(Chapter? chapter)
    {
        if (chapter is null)
        {
            return "<null>";
        }
        var builder = new StringBuilder();
        builder.Append(chapter.Number).Append('|').Append(chapter.Blocks.Count).Append('|');
        foreach (var (number, text) in chapter.VerseTexts())
        {
            builder.Append(number).Append(':').Append(text).Append(';');
        }
        return builder.ToString();
    }

    [Fact]
    public async Task Chapter_need_matches_a_direct_ModuleReader_read()
    {
        AwAuiTestData.RequireDataDirectory();
        var path = ReadingModulePath();
        using var reader = ModuleReader.Open(path);
        var source = new ModuleChapterDataSource(reader, new ModuleLayerDataSource(null, null));
        var reference = new ChapterRef("GEN", 1);

        var direct = reader.ReadChapter(reference.Book, (ushort)reference.Chapter);
        var loaded = await source.ReadAsync(ChapterLayer.NeedChapter, reference, CancellationToken.None);

        Assert.NotNull(direct);
        var chapter = Assert.IsType<Chapter>(loaded);
        Assert.Equal(VerseSignature(direct), VerseSignature(chapter));
        Assert.NotEmpty(chapter!.VerseTexts());
        Assert.Equal(1, source.ChapterReads);

        var again = await source.ReadAsync(ChapterLayer.NeedChapter, reference, CancellationToken.None);
        Assert.Equal(VerseSignature(direct), VerseSignature(Assert.IsType<Chapter>(again)));
        Assert.Equal(2, source.ChapterReads);
    }

    [Fact]
    public async Task Missing_chapter_unknown_need_and_missing_module_yield_null()
    {
        AwAuiTestData.RequireDataDirectory();
        using var reader = ModuleReader.Open(ReadingModulePath());
        var source = new ModuleChapterDataSource(reader, new ModuleLayerDataSource(null, null));
        Assert.Null(await source.ReadAsync(ChapterLayer.NeedChapter, new ChapterRef("GEN", 999), CancellationToken.None));
        Assert.Null(await source.ReadAsync(ChapterLayer.NeedChapter, new ChapterRef("XXX", 1), CancellationToken.None));
        Assert.Null(await source.ReadAsync("no-such-need", new ChapterRef("GEN", 1), CancellationToken.None));

        var empty = new ModuleChapterDataSource(null, new ModuleLayerDataSource(null, null));
        Assert.Null(await empty.ReadAsync(ChapterLayer.NeedChapter, new ChapterRef("GEN", 1), CancellationToken.None));
        Assert.Equal(1, empty.ChapterReads);
    }

    [Fact]
    public async Task Pipeline_loads_the_chapter_layer_in_one_batched_read()
    {
        AwAuiTestData.RequireDataDirectory();
        using var reader = ModuleReader.Open(ReadingModulePath());
        var source = new ModuleChapterDataSource(reader, new ModuleLayerDataSource(null, null));
        var registry = new ContributionRegistry();
        var pipeline = new ChapterDataPipeline(registry);
        pipeline.RegisterLayer(new ChapterLayer());
        var reference = new ChapterRef("GEN", 1);

        var data = await pipeline.LoadAsync(reference, new[] { LayerIds.Chapter }, source, CancellationToken.None);

        Assert.Equal(1, data.QueryCount);
        Assert.Equal(reference, data.Chapter);
        Assert.True(data.Layers.TryGetValue(LayerIds.Chapter, out var payload));
        var chapter = Assert.IsType<Chapter>(payload![ChapterLayer.NeedChapter]);
        Assert.Equal(VerseSignature(reader.ReadChapter("GEN", 1)), VerseSignature(chapter));
        Assert.Equal(1, source.ChapterReads);
    }

    [Fact]
    public async Task Unknown_layer_ids_are_soft_skipped_and_do_not_read()
    {
        AwAuiTestData.RequireDataDirectory();
        using var reader = ModuleReader.Open(ReadingModulePath());
        var source = new ModuleChapterDataSource(reader, new ModuleLayerDataSource(null, null));
        var pipeline = new ChapterDataPipeline(new ContributionRegistry());
        pipeline.RegisterLayer(new ChapterLayer());
        var data = await pipeline.LoadAsync(new ChapterRef("GEN", 1),
            new[] { LayerIds.Chapter, "layer.footnotes", "layer.strongs" }, source, CancellationToken.None);
        Assert.Equal(1, data.QueryCount);
        Assert.Single(data.Layers);
    }

    [Fact]
    public async Task Total_reads_and_payloads_do_not_depend_on_layer_order()
    {
        AwAuiTestData.RequireDataDirectory();
        using var reader = ModuleReader.Open(ReadingModulePath());
        var forwardLayers = new ModuleLayerDataSource(null, null);
        var reverseLayers = new ModuleLayerDataSource(null, null);
        var forward = new ModuleChapterDataSource(reader, forwardLayers);
        var reverse = new ModuleChapterDataSource(reader, reverseLayers);
        var forwardPipeline = new ChapterDataPipeline(new ContributionRegistry());
        forwardPipeline.RegisterLayer(new ChapterLayer());
        forwardPipeline.RegisterLayer(new XrefsLayer());
        forwardPipeline.RegisterLayer(new CompareLayer());
        var reversePipeline = new ChapterDataPipeline(new ContributionRegistry());
        reversePipeline.RegisterLayer(new CompareLayer());
        reversePipeline.RegisterLayer(new XrefsLayer());
        reversePipeline.RegisterLayer(new ChapterLayer());

        var order = new[] { LayerIds.Chapter, LayerIds.Xrefs, LayerIds.Compare };
        var reference = new ChapterRef("GEN", 1);
        var first = await forwardPipeline.LoadAsync(reference, order, forward, CancellationToken.None);
        var second = await reversePipeline.LoadAsync(reference, order.Reverse().ToArray(), reverse, CancellationToken.None);

        Assert.Equal(first.QueryCount, second.QueryCount);
        Assert.Equal(3, first.QueryCount);
        Assert.Equal(forward.ChapterReads, reverse.ChapterReads);
        Assert.Equal(forwardLayers.ReadsExecuted, reverseLayers.ReadsExecuted);
        Assert.Equal(first.QueryCount, forward.ChapterReads + forwardLayers.ReadsExecuted);
        Assert.Equal(second.QueryCount, reverse.ChapterReads + reverseLayers.ReadsExecuted);
        Assert.Equal(
            VerseSignature(Assert.IsType<Chapter>(first.Layers[LayerIds.Chapter][ChapterLayer.NeedChapter])),
            VerseSignature(Assert.IsType<Chapter>(second.Layers[LayerIds.Chapter][ChapterLayer.NeedChapter])));
        Assert.Equal(
            first.Layers.Keys.OrderBy(k => k, StringComparer.Ordinal),
            second.Layers.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Chapter_load_timing_on_a_real_module()
    {
        AwAuiTestData.RequireDataDirectory();
        var path = ReadingModulePath();
        using var reader = ModuleReader.Open(path);
        var source = new ModuleChapterDataSource(reader, new ModuleLayerDataSource(null, null));
        var reference = new ChapterRef("GEN", 1);
        var samples = new List<double>();
        for (var i = 0; i < 9; i++)
        {
            var watch = Stopwatch.StartNew();
            var loaded = await source.ReadAsync(ChapterLayer.NeedChapter, reference, CancellationToken.None);
            watch.Stop();
            Assert.IsType<Chapter>(loaded);
            if (i > 0)
            {
                samples.Add(watch.Elapsed.TotalMilliseconds);
            }
        }
        samples.Sort();
        var median = samples[samples.Count / 2];
        var outPath = Environment.GetEnvironmentVariable("M2_TIMINGS");
        if (!string.IsNullOrEmpty(outPath))
        {
            var text = new StringBuilder();
            text.AppendLine("module: russyn.sb (GEN 1)");
            text.AppendLine("path: " + path);
            text.AppendLine("runs (ms, after 1 warm-up): " + string.Join(", ", samples.Select(s => s.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))));
            text.AppendLine("median ms: " + median.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
            text.AppendLine("min ms: " + samples[0].ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
            text.AppendLine("max ms: " + samples[samples.Count - 1].ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
            text.AppendLine("measured: " + DateTime.UtcNow.ToString("u", System.Globalization.CultureInfo.InvariantCulture));
            var parent = Path.GetDirectoryName(Path.GetFullPath(outPath));
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }
            File.WriteAllText(outPath, text.ToString());
        }
        // ROADMAP Stage 3 exit budget for a chapter open is <= 50 ms: the samples must be
        // real measurements and the median has to sit well inside that budget.
        Assert.True(samples.Count == 8, "expected 8 timed samples after the warm-up run, got " + samples.Count);
        Assert.True(median > 0, "median must be a positive measurement, got " + median);
        Assert.True(median < 50.0, "chapter load median " + median + " ms exceeds the 50 ms chapter-open budget");
    }

    [Fact]
    public async Task Dispose_defers_reader_dispose_until_the_in_flight_read_finishes()
    {
        var reader = new BlockingReader();
        var source = new ModuleChapterDataSource(reader, new ModuleLayerDataSource(null, null));
        var read = source.ReadAsync(ChapterLayer.NeedChapter, new ChapterRef("GEN", 1), CancellationToken.None);

        Assert.True(reader.WaitEntered(TimeSpan.FromSeconds(10)), "the blocking read never started");
        // A module switch on the UI thread retires the source while that read is running.
        source.Dispose();
        Assert.Equal(0, Volatile.Read(ref reader.Disposed));
        Assert.Equal(1, source.InFlight);
        // A retired source refuses new reads instead of handing out a dead connection.
        Assert.Null(await source.ReadAsync(ChapterLayer.NeedChapter, new ChapterRef("GEN", 2), CancellationToken.None));
        Assert.Equal(0, Volatile.Read(ref reader.Disposed));

        reader.Release();
        var chapter = Assert.IsType<StudyBible.Core.Chapter>(await read);
        Assert.Equal((ushort)1, chapter.Number);
        Assert.Equal(1, Volatile.Read(ref reader.Disposed));
        Assert.Equal(0, source.InFlight);
        // Dispose is idempotent.
        source.Dispose();
        Assert.Equal(1, Volatile.Read(ref reader.Disposed));
    }

    [Fact]
    public async Task Concurrent_chapter_loads_on_one_source_are_serialized()
    {
        AwAuiTestData.RequireDataDirectory();
        using var reader = ModuleReader.Open(ReadingModulePath());
        var source = new ModuleChapterDataSource(reader, new ModuleLayerDataSource(null, null));
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var loads = new List<Task<object?>>();
            for (var i = 0; i < 8; i++)
            {
                loads.Add(source.ReadAsync(ChapterLayer.NeedChapter, new ChapterRef("GEN", (i % 3) + 1), CancellationToken.None));
            }
            // A ModuleReader wraps one SQLite connection: parallel loads must queue on the
            // read gate, never touch the connection from two threads at once.
            var results = await Task.WhenAll(loads);
            Assert.Equal(8, results.Length);
            foreach (var result in results)
            {
                Assert.IsType<StudyBible.Core.Chapter>(result);
            }
            Assert.Equal(0, source.InFlight);
        }
        Assert.Equal(320, source.ChapterReads);
    }

    /// <summary>IModuleReader that blocks inside ReadChapter until the test releases it.</summary>
    private sealed class BlockingReader : IModuleReader
    {
        private readonly ManualResetEventSlim _entered = new(false);
        private readonly ManualResetEventSlim _release = new(false);
        public int Disposed;

        public ModuleMeta Meta { get; } = new("fake", "Fake", "ru", "ltr", "rsc", "syn", "syn", "1",
            Array.Empty<string>(), new Dictionary<string, string>());

        public IReadOnlyDictionary<string, long> BookIds { get; } = new Dictionary<string, long> { ["GEN"] = 1 };

        public bool HasSpanPack => false;
        public bool HasEmbeddedFts => false;

        public StudyBible.Core.Chapter? ReadChapter(string bookCode, ushort chapter)
        {
            _entered.Set();
            _release.Wait(TimeSpan.FromSeconds(10));
            return new StudyBible.Core.Chapter { Number = chapter };
        }

        public bool WaitEntered(TimeSpan timeout) => _entered.Wait(timeout);

        public void Release() => _release.Set();

        public void Dispose() => Interlocked.Increment(ref Disposed);
    }
}
