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
        var path = AwAuiTestData.ModuleFile("russyn.sb");
        Assert.NotNull(path);
        return path!;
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
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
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
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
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
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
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
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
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
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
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
        if (AwAuiTestData.DataDirectory() is null)
        {
            return;
        }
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
        Assert.True(median >= 0);
    }
}
