using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StudyBible.App;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

public class ChapterPipelineTests
{
    [Fact]
    public void Registry_rejects_duplicate_ids_and_orders_by_order_then_id()
    {
        var registry = new ContributionRegistry();
        registry.Register(new Contribution("layer.compare", ContributionKind.Layer, Array.Empty<string>(), 10));
        registry.Register(new Contribution("layer.xrefs", ContributionKind.Layer, Array.Empty<string>(), 20));
        Assert.Throws<ArgumentException>(() =>
            registry.Register(new Contribution("layer.xrefs", ContributionKind.Layer, Array.Empty<string>(), 99)));
        var ordered = registry.OfKind(ContributionKind.Layer);
        Assert.Equal(new[] { "layer.compare", "layer.xrefs" }, ordered.Select(c => c.Id).ToArray());
    }

    [Fact]
    public async Task Batch_loads_two_layers_with_one_query_per_need_and_soft_skips_unknown_typeids()
    {
        var pipeline = BuildPipeline();
        var source = new FakeSource();
        // "layer.knowledge" is deliberately NOT registered: a saved layout referencing it
        // must be skipped softly, not crash the load.
        var data = await pipeline.LoadAsync(
            new ChapterRef("GEN", 1),
            new[] { "layer.xrefs", "layer.compare", "layer.knowledge" },
            source, CancellationToken.None);
        Assert.Equal(2, data.QueryCount); // one batched read per distinct need, not per verse
        Assert.Equal(2, source.Reads.Count);
        Assert.Equal(2, data.Layers.Count);
        Assert.True(data.Layers.ContainsKey("layer.xrefs"));
        Assert.True(data.Layers.ContainsKey("layer.compare"));
        Assert.False(data.Layers.ContainsKey("layer.knowledge"));
    }

    [Fact]
    public async Task Fast_navigation_cancels_stale_batch_mid_read_and_commits_only_the_last_chapter()
    {
        var pipeline = BuildPipeline();
        var source = new SlowSource(perNeedMs: 60);
        var loader = new ChapterNavigationLoader(pipeline, source,
            new[] { "layer.xrefs", "layer.compare" });

        var gen1 = new ChapterRef("GEN", 1);
        var first = loader.NavigateAsync(gen1);
        // Wait until chapter 1's batch is genuinely inside its first read, then navigate away.
        await source.StartedFirstRead.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = loader.NavigateAsync(new ChapterRef("GEN", 2));
        var third = loader.NavigateAsync(new ChapterRef("GEN", 3));
        await Task.WhenAll(first, second, third);

        // Final state is chapter 3…
        Assert.NotNull(loader.Data);
        Assert.Equal(new ChapterRef("GEN", 3), loader.Data!.Chapter);
        Assert.Equal(1, loader.Completed);
        // …and the FACT of cancellation is proven, not just the outcome: chapter 1 was
        // interrupted inside an in-flight read (ct fired mid-read), and no stale batch
        // was ever committed. Started=3, completed=1, so 2 loads died by cancellation.
        Assert.Equal(3, loader.Started);
        Assert.True(loader.Cancelled + loader.Discarded >= 2,
            $"expected 2 stale loads cancelled/discarded, got cancelled={loader.Cancelled} discarded={loader.Discarded}");
        Assert.True(source.InterruptedMidRead.Count >= 1,
            "at least one stale load must have been interrupted inside a read, not before starting");
        Assert.Contains(gen1, source.InterruptedMidRead);
    }

    [Fact]
    public void ReadXrefs_reads_shared_xref_set_rows_in_block_seq_order()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO spans VALUES(1,1,0,0,'x',NULL,1,NULL,NULL,'','','+','Heb 11:3; Acts 14:15')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,1,'x',NULL,1,NULL,NULL,'','','+','John 1:3')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,2,'x',NULL,3,NULL,NULL,'','','-','Ps 90:2')");
            Exec(db, "INSERT INTO spans VALUES(1,1,2,0,'x',NULL,NULL,NULL,NULL,'','','','ignored-null-verse')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,3,'t',NULL,1,0,1,'','','','')");
        });
        try
        {
            using var module = ModuleReader.Open(path);
            var xrefs = module.ReadXrefs("GEN", 1);
            Assert.Equal(3, xrefs.Count);
            Assert.Equal(((ushort)1, "Heb 11:3; Acts 14:15"), (xrefs[0].Verse, xrefs[0].Text));
            Assert.Equal(((ushort)1, "John 1:3"), (xrefs[1].Verse, xrefs[1].Text));
            Assert.Equal(((ushort)3, "Ps 90:2"), (xrefs[2].Verse, xrefs[2].Text));
            Assert.Empty(module.ReadXrefs("MAL", 1));
        }
        finally { File.Delete(path); }
    }

    private static ChapterDataPipeline BuildPipeline()
    {
        var registry = new ContributionRegistry();
        var pipeline = new ChapterDataPipeline(registry);
        pipeline.RegisterLayer(new XrefsLayer(), order: 20);
        pipeline.RegisterLayer(new CompareLayer(), order: 10);
        return pipeline;
    }

    private sealed class FakeSource : IChapterDataSource
    {
        public readonly List<string> Reads = new();
        public Task<object?> ReadAsync(string needKind, ChapterRef chapter, CancellationToken ct)
        {
            Reads.Add(needKind + "@" + chapter);
            return Task.FromResult<object?>("payload-" + needKind);
        }
    }

    private sealed class SlowSource : IChapterDataSource
    {
        private readonly int _perNeedMs;
        public readonly TaskCompletionSource StartedFirstRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<ChapterRef> InterruptedMidRead = new();

        public SlowSource(int perNeedMs)
        {
            _perNeedMs = perNeedMs;
        }

        public async Task<object?> ReadAsync(string needKind, ChapterRef chapter, CancellationToken ct)
        {
            StartedFirstRead.TrySetResult();
            try
            {
                await Task.Delay(_perNeedMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (InterruptedMidRead)
                {
                    InterruptedMidRead.Add(chapter);
                }
                throw;
            }
            return "payload";
        }
    }

    private static string CreateModule(Action<SqliteConnection> fill)
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-layer-test-" + Guid.NewGuid().ToString("N") + ".sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
INSERT INTO meta VALUES('format_version','1'),('id','layer-test'),('title','T'),('language','en'),('direction','ltr'),('versification','eng'),('name_profile','eng'),('book_order','eng'),('version','1'),('required','pack');
INSERT INTO books VALUES(1,'GEN',1,'Genesis');
");
        fill(db);
        Exec(db, "PRAGMA application_id=" + 0x53424D31);
        return path;
    }

    private static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }
}
