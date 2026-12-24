using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StudyBible.Data;
using Xunit;
using ZstdSharp;

namespace StudyBible.Tests;

/// <summary>
/// OQ 158: a cached .sb published by one process/thread must not be evicted under
/// another process/thread before its reader opens it. EnsureUnpacked writes a per-open
/// pending marker before publishing and the consuming open clears it only after SQLite
/// is open; Evict never removes an entry with a live marker, so no timeout can expire
/// the protection of a stalled reader.
/// </summary>
public class ModuleCacheEvictionRaceTests
{
    [Fact]
    public void Evict_preserves_an_entry_with_a_live_pending_marker()
    {
        using var scratch = new Scratch();
        var entry = WriteSizedFile(scratch.Path, "pending-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        var marker = WritePending(entry, Environment.ProcessId, CurrentStartTicks());

        var left = ModuleCache.Evict(scratch.Path, 0);
        Assert.True(File.Exists(entry), "an entry with a live pending marker was evicted before its reader could open it");
        Assert.True(File.Exists(marker));
        Assert.Equal(4096, left);
    }

    [Fact]
    public void Evict_collects_dead_writer_markers()
    {
        using var scratch = new Scratch();
        var stale = WriteSizedFile(scratch.Path, "stale-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        var staleMarker = WritePending(stale, 999999, 1);
        // .sb.lease is not a cache marker format: Evict must never delete such a user file.
        var foreignLease = WriteSizedFile(scratch.Path, "foreign.sb.lease", 2048, DateTime.UtcNow.AddHours(-3));
        var live = WriteSizedFile(scratch.Path, "live-0123456789abcdef.sb", 1024, DateTime.UtcNow.AddHours(-4));
        var liveMarker = WritePending(live, Environment.ProcessId, CurrentStartTicks());

        var left = ModuleCache.Evict(scratch.Path, 0);
        Assert.False(File.Exists(stale));
        Assert.False(File.Exists(staleMarker));
        Assert.True(File.Exists(foreignLease));
        Assert.True(File.Exists(live));
        Assert.True(File.Exists(liveMarker));
        Assert.Equal(1024, left); // .sb.lease is not counted as a cached .sb entry
    }

    [Fact]
    public void Stray_zero_start_tick_marker_is_collected()
    {
        using var scratch = new Scratch();
        // No matching .sb for either stray marker: only the marker sweep can remove them.
        var zeroTick = WritePending(Path.Combine(scratch.Path, "zero-0123456789abcdef.sb"), 1, 0);
        var foreign = Path.Combine(scratch.Path, "stray-0123456789abcdef.sb.pending.foreign");
        File.WriteAllText(foreign, "");
        var valid = WriteSizedFile(scratch.Path, "valid-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-1));
        var liveMarker = WritePending(valid, Environment.ProcessId, CurrentStartTicks());
        var inFlight = valid + ".pending." + Environment.ProcessId + "." + CurrentStartTicks() + "." +
            Guid.NewGuid().ToString("N") + ".tmp." + Guid.NewGuid().ToString("N");
        File.WriteAllText(inFlight, "");

        Assert.Equal(4096, ModuleCache.Evict(scratch.Path, 0));
        Assert.False(File.Exists(zeroTick), "a zero-start-tick marker with no matching .sb was not swept");
        Assert.False(File.Exists(foreign), "a foreign .pending. marker-shaped file was not swept");
        Assert.True(File.Exists(liveMarker));
        Assert.True(File.Exists(inFlight), "an in-flight marker tmp was swept");
        Assert.True(File.Exists(valid));
    }

    [Theory]
    [InlineData("[KJV] Bible-0123456789abcdef.sb")]
    [InlineData("Bible*?-0123456789abcdef.sb")]
    public async Task Glob_metacharacters_in_module_name_do_not_break_live_marker_recheck(string victimName)
    {
        // '*' and '?' are illegal in Windows file names; xUnit 2.9.3 has no dynamic Skip.
        if (OperatingSystem.IsWindows() && victimName.IndexOfAny(new[] { '*', '?' }) >= 0)
        {
            return;
        }
        var observed = 0;
        for (var round = 0; round < 6 && Volatile.Read(ref observed) == 0; round++)
        {
            using var scratch = new Scratch();
            var cache = Path.Combine(scratch.Path, "cache");
            Directory.CreateDirectory(cache);
            for (var i = 0; i < 400; i++)
            {
                WriteSizedFile(cache, "pad-" + i.ToString("D3") + "-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-3).AddSeconds(i));
            }
            for (var i = 0; i < 400; i++)
            {
                WriteSizedFile(cache, "tail-" + i.ToString("D3") + "-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2).AddSeconds(i));
            }
            var victim = WriteSizedFile(cache, victimName, 4096, DateTime.UtcNow.AddHours(-1));

            // The marker is created after EvictCore's snapshot, so protection comes
            // solely from the per-delete live-marker re-check.
            using var watcher = new FileSystemWatcher(cache) { InternalBufferSize = 65536, EnableRaisingEvents = true };
            using var lastPadDeleted = new ManualResetEventSlim(false);
            string? marker = null;
            watcher.Deleted += (_, e) =>
            {
                if (e.Name == "pad-390-0123456789abcdef.sb")
                {
                    marker = TryPublishMarkerWhileEntryExists(victim);
                    lastPadDeleted.Set();
                }
            };
            var evicted = Task.Run(() => ModuleCache.Evict(cache, 1L));
            try
            {
                Assert.True(lastPadDeleted.Wait(TimeSpan.FromSeconds(30)), "evictor did not reach the marker-trigger pad");
                await evicted;
            }
            finally
            {
                watcher.EnableRaisingEvents = false; // prevent a late callback touching the next round
                try { await evicted; } catch { }
            }
            if (MarkerLandedAndEntrySurvived(marker, victim, "per-delete re-check missed a live marker for a name with glob metacharacters"))
            {
                Interlocked.Increment(ref observed);
            }
        }
        Assert.True(Volatile.Read(ref observed) > 0, "never observed the post-snapshot window for " + victimName);
    }

    [Fact]
    public void Ensure_unpacked_entry_survives_a_sibling_eviction_pass_before_sqlite_open()
    {
        using var scratch = new Scratch();
        var source = CreateZstdSbz(scratch.Path, "race");
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);

        var cached = ModuleCache.EnsureUnpacked(source, cache, 1L);
        Assert.Contains(Directory.EnumerateFiles(cache), p => IsStrictMarker(Path.GetFileName(p)));

        // A sibling process has its own Pinned set: its Evict knows nothing about our entry.
        ModuleCache.Evict(cache, 1L);

        Assert.True(File.Exists(cached), "sibling Evict deleted the entry between publish and open");
        using (var db = new SqliteConnection("Data Source=" + cached + ";Mode=ReadOnly;Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM payload";
            Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
        }

        // Once the reader releases its pending marker, the budget applies again.
        DeletePendingMarkers(cache);
        ModuleCache.Evict(cache, 0);
        Assert.False(File.Exists(cached));
    }

    [Fact]
    public async Task Concurrent_ensure_unpacked_and_evict_never_lose_the_entry()
    {
        using var scratch = new Scratch();
        var source = CreateZstdSbz(scratch.Path, "concurrent");
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        var fillers = new List<string>();
        for (var i = 0; i < 16; i++)
        {
            fillers.Add(WriteSizedFile(cache, "filler-" + i.ToString("D2") + "-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2)));
        }

        using var stop = new CancellationTokenSource();
        var evictions = 0;
        var evictor = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                ModuleCache.Evict(cache, 1L);
                Interlocked.Increment(ref evictions);
                Thread.Yield();
            }
        });
        try
        {
            for (var i = 0; i < 80; i++)
            {
                var cached = ModuleCache.EnsureUnpacked(source, cache, 1L);
                using (var db = new SqliteConnection("Data Source=" + cached + ";Mode=ReadOnly;Pooling=False"))
                {
                    db.Open();
                    using var command = db.CreateCommand();
                    command.CommandText = "SELECT COUNT(*) FROM payload";
                    Assert.Equal(1L, Convert.ToInt64(command.ExecuteScalar()));
                }
                // Release this opener's marker so the entry really is evictable between iterations.
                DeletePendingMarkers(cache);
            }
        }
        finally
        {
            stop.Cancel();
            await evictor;
        }
        Assert.True(evictions > 0, "the adversarial Evict task never ran (vacuous test)");
        Assert.Contains(fillers, f => !File.Exists(f));
    }

    [Fact]
    public async Task Pin_and_trim_rechecks_live_markers_created_after_its_snapshot()
    {
        var effective = 0;
        // A late inotify event can miss the window; each retry gets a fresh scratch/cache
        // and a distinct victim name so a queued callback can never touch a later round.
        for (var round = 0; round < 6 && Volatile.Read(ref effective) == 0; round++)
        {
            using var scratch = new Scratch();
            var source = CreateZstdSbz(scratch.Path, "snapshot");
            var cache = Path.Combine(scratch.Path, "cache");
            Directory.CreateDirectory(cache);
            for (var i = 0; i < 400; i++)
            {
                WriteSizedFile(cache, "pad-" + i.ToString("D3") + "-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2).AddSeconds(i));
            }
            var victim = WriteSizedFile(cache, "victim-" + round + "-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-1));

            using var watcher = new FileSystemWatcher(cache) { InternalBufferSize = 65536, EnableRaisingEvents = true };
            using var firstDeleted = new ManualResetEventSlim(false);
            string? marker = null;
            watcher.Deleted += (_, e) =>
            {
                if (e.Name == "pad-000-0123456789abcdef.sb")
                {
                    marker = TryPublishMarkerWhileEntryExists(victim);
                    firstDeleted.Set();
                }
            };
            // Hold the gate so PinAndTrim's EvictCore runs on the ungated path.
            using var gateHolder = new FileStream(Path.Combine(cache, ".sb-lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            var task = Task.Run(() => ModuleCache.EnsureUnpacked(source, cache, 1L));
            try
            {
                Assert.True(firstDeleted.Wait(TimeSpan.FromSeconds(30)), "EvictCore delete loop did not start");
                await task;
            }
            finally
            {
                watcher.EnableRaisingEvents = false;
                try { await task; } catch { }
            }
            if (MarkerLandedAndEntrySurvived(marker, victim, "ungated PinAndTrim deleted an entry whose live marker appeared after its snapshot"))
            {
                Interlocked.Increment(ref effective);
            }
        }
        Assert.True(Volatile.Read(ref effective) > 0, "never observed the post-snapshot window");
    }

    [Fact]
    public async Task Gated_evictor_does_not_delete_a_marker_created_by_a_timed_out_reader()
    {
        var observed = 0;
        for (var round = 0; round < 6 && Volatile.Read(ref observed) == 0; round++)
        {
            using var scratch = new Scratch();
            var cache = Path.Combine(scratch.Path, "cache");
            Directory.CreateDirectory(cache);
            var target = WriteSizedFile(cache, "victim-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-1));
            for (var i = 0; i < 400; i++)
            {
                WriteSizedFile(cache, "pad-" + i.ToString("D3") + "-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2).AddSeconds(i));
            }
            // 400 tail entries give the watcher callback time to publish the marker
            // before EvictCore reaches the victim.
            for (var i = 0; i < 400; i++)
            {
                WriteSizedFile(cache, "tail-" + i.ToString("D3") + "-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-1).AddSeconds(-400 + i));
            }
            // EvictCore holds the gate for this whole pass. A reader whose gate wait
            // expired creates its marker after EvictCore's snapshot but before the
            // victim's turn in the delete loop (signalled by the marker-trigger pad's deletion).
            using var watcher = new FileSystemWatcher(cache) { InternalBufferSize = 65536, EnableRaisingEvents = true };
            using var lastPadDeleted = new ManualResetEventSlim(false);
            string? marker = null;
            watcher.Deleted += (_, e) =>
            {
                if (e.Name == "pad-390-0123456789abcdef.sb")
                {
                    marker = TryPublishMarkerWhileEntryExists(target);
                    lastPadDeleted.Set();
                }
            };
            var evicted = Task.Run(() => ModuleCache.Evict(cache, 1L));
            try
            {
                Assert.True(lastPadDeleted.Wait(TimeSpan.FromSeconds(30)), "evictor did not reach the marker-trigger pad");
                await evicted;
            }
            finally
            {
                watcher.EnableRaisingEvents = false;
                try { await evicted; } catch { }
            }
            if (MarkerLandedAndEntrySurvived(marker, target, "gated Evict deleted an entry whose live marker appeared after its snapshot"))
            {
                Interlocked.Increment(ref observed);
            }
        }
        Assert.True(Volatile.Read(ref observed) > 0, "never observed the gated-evictor mid-pass window");
    }

    [Fact]
    public void Module_name_containing_pending_tag_is_counted_and_protected_by_its_marker()
    {
        using var scratch = new Scratch();
        var plain = WriteSizedFile(scratch.Path, "bible.pending.txt-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-3));
        var entry = WriteSizedFile(scratch.Path, "bible.pending.txt-1111111111111111.sb", 4096, DateTime.UtcNow.AddHours(-2));
        var marker = WritePending(entry, Environment.ProcessId, CurrentStartTicks());
        var left = ModuleCache.Evict(scratch.Path, 0);
        Assert.False(File.Exists(plain), "a .sb whose name contains .pending. must be counted by the budget");
        Assert.True(File.Exists(entry), "the marker must resolve to the last .pending. tag, not the module stem's");
        Assert.True(File.Exists(marker));
        Assert.Equal(4096, left);
    }

    [Fact]
    public void Unpack_temp_for_entry_with_inner_pending_is_swept_when_no_live_marker()
    {
        using var scratch = new Scratch();
        var staleAge = DateTime.UtcNow.AddSeconds(-(ModuleCache.StaleTmpSeconds + 60));
        // The entry's stem contains ".pending." but is not a parseable marker; its
        // unpack temp has ".pending." before ".tmp." and must still resolve to the
        // .sb entry instead of being ignored as an unknown file.
        var entry = WriteSizedFile(scratch.Path, "bible.pending.txt-0123456789abcdef.sb", 4096, staleAge);
        var marker = WritePending(entry, Environment.ProcessId, CurrentStartTicks());
        var staleTmp = entry + ".tmp." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(staleTmp, "");
        File.SetLastWriteTimeUtc(staleTmp, staleAge);

        Assert.Equal(4096, ModuleCache.Evict(scratch.Path, 4096));
        Assert.True(File.Exists(staleTmp), "a temp of an entry with a live marker must not be collected");
        Assert.True(File.Exists(entry));

        ModuleCache.ReleasePending(marker);
        Assert.Equal(4096, ModuleCache.Evict(scratch.Path, 4096));
        Assert.False(File.Exists(staleTmp), "a stale unpack temp with an unparseable .pending. in the stem was never swept");
        Assert.True(File.Exists(entry), "the .sb entry itself must never be treated as a temp");
    }

    [Fact]
    public void ReleasePending_removes_only_the_callers_own_marker()
    {
        using var scratch = new Scratch();
        var entry = WriteSizedFile(scratch.Path, "shared-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        var mine = WritePending(entry, Environment.ProcessId, CurrentStartTicks());
        var other = WritePending(entry, Environment.ProcessId, CurrentStartTicks());

        ModuleCache.ReleasePending(mine);
        Assert.False(File.Exists(mine));
        Assert.True(File.Exists(other));
        Assert.Equal(4096, ModuleCache.Evict(scratch.Path, 0));
        Assert.True(File.Exists(entry));
    }

    [Fact]
    public async Task Invalidate_respects_another_openers_live_marker()
    {
        using var scratch = new Scratch();
        var entry = WriteSizedFile(scratch.Path, "live-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        using var worker = StartWorker("idle", scratch.Path);
        try
        {
            await WaitForCount(Path.Combine(scratch.Path, "worker.idle.count"), 1, 60000, worker);
            var startTicks = Process.GetProcessById(worker.Id).StartTime.ToUniversalTime().Ticks;
            var marker = WritePending(entry, worker.Id, startTicks);
            ModuleCache.Invalidate(entry);
            Assert.True(File.Exists(entry), "Invalidate deleted an entry protected by a foreign live process");
            Assert.True(File.Exists(marker));
        }
        finally
        {
            StopWorker(worker, scratch.Path);
        }
        Assert.Equal(0, await FinishWorker(worker, scratch.Path));
        ModuleCache.Evict(scratch.Path, 0); // dead-writer sweep collects the foreign marker
        Assert.DoesNotContain(Directory.EnumerateFiles(scratch.Path), p => IsStrictMarker(Path.GetFileName(p)));
    }

    [Fact]
    public void Corrupt_cached_entry_is_rebuilt_once_by_ModuleReader_Open()
    {
        using var scratch = new Scratch();
        var source = CreateRealModuleSbz(scratch.Path);
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        using (var first = ModuleReader.Open(source, cache, 1L))
        {
            Assert.Equal("oracle-test", first.Meta.Id);
        }
        var cached = Directory.EnumerateFiles(cache).Single(p => p.EndsWith(".sb", StringComparison.Ordinal));
        using (var corrupt = new FileStream(cached, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            corrupt.Write(new byte[32], 0, 32); // destroy SQLite header
        }
        using var rebuilt = ModuleReader.Open(source, cache, 1L);
        Assert.Equal("oracle-test", rebuilt.Meta.Id);
    }

    [Fact]
    public async Task Marker_less_publish_survives_a_sibling_evict_via_open_retry()
    {
        // xUnit 2.9.3 has no dynamic Skip; NAME_MAX=255 is a Unix limit and Windows
        // paths have different name limits.
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var observed = 0;
        // Retry when the spin adversary loses the scheduling race and the open finishes
        // before Evict sees the marker-less entry; each round gets a fresh scratch/cache.
        for (var round = 0; round < 5 && Volatile.Read(ref observed) == 0; round++)
        {
            using var scratch = new Scratch();
            var source = CreateRealModuleSbz(scratch.Path, new string('a', 142));
            var cache = Path.Combine(scratch.Path, "cache");
            Directory.CreateDirectory(cache);
            var cached = ModuleCache.CachedPath(source, cache);
            // Marker tmp name (~283 chars) exceeds NAME_MAX while PrepareTmp's tmp
            // (~223 chars) fits, forcing a marker-less publish.
            var deletedDuringOpen = 0;
            var openFinished = 0;
            using var stop = new CancellationTokenSource();
            // Spin Evict while the multi-megabyte unpack runs; stop as soon as one
            // marker-less entry is confirmed deleted during the open (the open rebuilds once).
            var adversary = Task.Run(() =>
            {
                var spin = new SpinWait();
                while (Volatile.Read(ref deletedDuringOpen) == 0 &&
                    Volatile.Read(ref openFinished) == 0 && !stop.IsCancellationRequested)
                {
                    if (File.Exists(cached))
                    {
                        ModuleCache.Evict(cache, 1L);
                        if (!File.Exists(cached) && Volatile.Read(ref openFinished) == 0)
                        {
                            Interlocked.Increment(ref deletedDuringOpen);
                        }
                    }
                    spin.SpinOnce();
                }
            });
            ModuleReader opened;
            try
            {
                opened = await Task.Run(() => ModuleReader.Open(source, cache, 1L));
            }
            finally
            {
                Volatile.Write(ref openFinished, 1);
                stop.Cancel();
                await adversary;
            }
            using (opened)
            {
                Assert.Equal("oracle-test", opened.Meta.Id);
            }
            if (Volatile.Read(ref deletedDuringOpen) >= 1)
            {
                Interlocked.Increment(ref observed);
            }
        }
        Assert.True(Volatile.Read(ref observed) > 0,
            "sibling Evict never deleted the marker-less entry before SQLite opened it");
    }

    [Fact]
    public void In_flight_marker_tmp_is_not_deleted_by_dead_marker_sweep()
    {
        using var scratch = new Scratch();
        var entry = WriteSizedFile(scratch.Path, "created-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        var markerTmp = entry + ".pending." + Environment.ProcessId + "." + CurrentStartTicks() + "." +
            Guid.NewGuid().ToString("N") + ".tmp." + Guid.NewGuid().ToString("N");
        File.WriteAllText(markerTmp, "");
        ModuleCache.Invalidate(entry);
        Assert.True(File.Exists(markerTmp), "a concurrent creator's in-flight marker temp was deleted");
    }

    [Fact]
    public void Gate_contention_never_fails_an_open_and_leaves_no_tmp_file()
    {
        using var scratch = new Scratch();
        var source = CreateZstdSbz(scratch.Path, "contended");
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        var cached = ModuleCache.EnsureUnpacked(source, cache, 1L);
        DeletePendingMarkers(cache);
        var length = new FileInfo(cached).Length;

        // Hold the directory gate as another process would.
        using var holder = new FileStream(Path.Combine(cache, ".sb-lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
        Assert.Equal(length, ModuleCache.Evict(cache, length));
        Assert.Equal(cached, ModuleCache.EnsureUnpacked(source, cache, 1L));

        // Force a fresh unpack under contention: it must succeed and clean its .tmp.
        File.Delete(cached);
        Assert.False(File.Exists(cached));
        var reopened = ModuleCache.EnsureUnpacked(source, cache, 1L);
        Assert.True(File.Exists(reopened));
        Assert.DoesNotContain(Directory.EnumerateFiles(cache), p => Path.GetFileName(p).Contains(".tmp.", StringComparison.Ordinal));
    }

    [Fact]
    public void Readonly_cache_directory_with_a_valid_entry_can_still_be_reused()
    {
        // xUnit 2.9.3 has no dynamic Skip API; on Windows/root Unix permission bits
        // cannot be exercised, so this guard returns without asserting.
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return;
        }
        using var scratch = new Scratch();
        var source = CreateZstdSbz(scratch.Path, "readonly");
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        var cached = ModuleCache.EnsureUnpacked(source, cache, 1L);
        DeletePendingMarkers(cache);

        const UnixFileMode readOnlyMode = UnixFileMode.UserRead | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        const UnixFileMode writableMode = readOnlyMode | UnixFileMode.UserWrite;
        File.SetUnixFileMode(cache, readOnlyMode);
        try
        {
            Assert.Equal(cached, ModuleCache.EnsureUnpacked(source, cache, 1L));
            // A read-only directory cannot create markers or be evicted by cooperating
            // processes either, so reuse is best-effort without a marker.
            Assert.DoesNotContain(Directory.EnumerateFiles(cache), f => IsStrictMarker(Path.GetFileName(f)));
            using var db = new SqliteConnection("Data Source=" + cached + ";Mode=ReadOnly;Pooling=False");
            db.Open();
        }
        finally
        {
            File.SetUnixFileMode(cache, writableMode);
        }
    }

    [Fact]
    public void Eviction_failures_during_pin_trim_never_fail_the_open()
    {
        // xUnit 2.9.3 has no dynamic Skip API; on Windows/root Unix permission bits
        // cannot be exercised, so this guard returns without asserting.
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return;
        }
        using var scratch = new Scratch();
        var source = CreateZstdSbz(scratch.Path, "shielded");
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        // Write + execute without read: publishing works, Directory.EnumerateFiles in
        // PinAndTrim's EvictCore throws UnauthorizedAccessException.
        const UnixFileMode writeExecute = UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode readable = writeExecute | UnixFileMode.UserRead;
        File.SetUnixFileMode(cache, writeExecute);
        try
        {
            Assert.Equal(0, ModuleCache.Evict(cache, 0));
            var cached = ModuleCache.EnsureUnpacked(source, cache, 1L);
            Assert.True(File.Exists(cached));
            using var db = new SqliteConnection("Data Source=" + cached + ";Mode=ReadOnly;Pooling=False");
            db.Open();
        }
        finally
        {
            File.SetUnixFileMode(cache, readable);
        }
    }

    [Fact]
    public async Task Invalidate_keeps_a_foreign_live_marker_when_the_entry_cannot_be_deleted()
    {
        // On Windows FileAttributes.ReadOnly blocks deleting the entry while the directory
        // stays writable (pre-fix DeleteAllMarkersFor could still delete the live marker).
        // On Unix a single file cannot be made undeletable in a writable directory without
        // another user's ownership or root: r-x on the directory also blocks marker
        // enumeration/deletion, so even pre-fix source passes there. Skip explicitly on
        // Unix; the platform-independent companion test below distinguishes the fix there.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        using var scratch = new Scratch();
        var entry = WriteSizedFile(scratch.Path, "locked-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        using var worker = StartWorker("idle", scratch.Path);
        try
        {
            await WaitForCount(Path.Combine(scratch.Path, "worker.idle.count"), 1, 60000, worker);
            var startTicks = Process.GetProcessById(worker.Id).StartTime.ToUniversalTime().Ticks;
            var liveMarker = WritePending(entry, worker.Id, startTicks);
            MakeUndeletable(entry);
            try
            {
                // Excluding the foreign marker makes IsProtectedNow return false, so
                // Invalidate reaches the cleanup after a failed TryDelete.
                ModuleCache.Invalidate(entry, liveMarker);
                Assert.True(File.Exists(entry), "entry was unexpectedly deleted");
                Assert.True(File.Exists(liveMarker), "Invalidate deleted a live marker even though TryDelete failed");
            }
            finally
            {
                MakeDeletable(entry);
            }
        }
        finally
        {
            StopWorker(worker, scratch.Path);
        }
        Assert.Equal(0, await FinishWorker(worker, scratch.Path));
    }

    [Fact]
    public void Invalidate_clears_only_dead_markers_after_deleting_the_entry()
    {
        // Platform-independent counterpart of the permission test: pre-fix
        // DeleteAllMarkersFor removed every marker of the entry (including live ones),
        // whereas Invalidate now clears only dead markers and preserves live markers.
        using var scratch = new Scratch();
        var entry = WriteSizedFile(scratch.Path, "cleanup-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        var live = WritePending(entry, Environment.ProcessId, CurrentStartTicks());
        var dead = WritePending(entry, 999999, 1);
        ModuleCache.Invalidate(entry, live);
        Assert.False(File.Exists(entry), "unprotected entry was not deleted");
        Assert.False(File.Exists(dead), "dead marker of the removed entry was not cleaned up");
        Assert.True(File.Exists(live), "Invalidate deleted a live marker after removing the entry");
    }

    [Fact]
    public void Marker_for_target_name_containing_tmp_is_indexed_and_protects_the_entry()
    {
        using var scratch = new Scratch();
        // A source stem with an inner dot produces a cached entry whose name contains
        // ".tmp." (e.g. bible.tmp.v2-<key>.sb). It must never be mistaken for a stale
        // temp file, even when older than StaleTmpSeconds, and its live marker must
        // protect it from eviction with a zero budget.
        var staleAge = DateTime.UtcNow.AddSeconds(-(ModuleCache.StaleTmpSeconds + 60));
        var entry = WriteSizedFile(scratch.Path, "bible.tmp.v2-0123456789abcdef.sb", 4096, staleAge);
        var marker = WritePending(entry, Environment.ProcessId, CurrentStartTicks());
        var inFlight = marker + ".tmp." + Guid.NewGuid().ToString("N");
        File.WriteAllText(inFlight, "");
        var staleTmp = entry + ".tmp." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(staleTmp, "");
        File.SetLastWriteTimeUtc(staleTmp, staleAge);
        var orphanTmp = Path.Combine(scratch.Path, "orphan-0123456789abcdef.sb.tmp." +
            Environment.ProcessId + "." + Guid.NewGuid().ToString("N"));
        File.WriteAllText(orphanTmp, "");
        File.SetLastWriteTimeUtc(orphanTmp, staleAge);

        Assert.Equal(4096, ModuleCache.Evict(scratch.Path, 0));
        Assert.True(File.Exists(entry), "a cached entry with an inner .tmp. in its stem must not be classified as a stale temp file");
        Assert.True(File.Exists(marker));
        Assert.True(File.Exists(inFlight), "an in-flight marker temp must not be swept");
        Assert.True(File.Exists(staleTmp), "a temp of an entry with a live marker must not be collected");
        Assert.False(File.Exists(orphanTmp), "a real stale unpack temp must still be collected");
    }

    [Fact]
    public async Task Invalidate_exclude_marker_ignores_own_marker_and_preserves_foreign_live_markers()
    {
        using var scratch = new Scratch();
        var entry = WriteSizedFile(scratch.Path, "own-0123456789abcdef.sb", 4096, DateTime.UtcNow.AddHours(-2));
        var ownMarker = WritePending(entry, Environment.ProcessId, CurrentStartTicks());
        using var worker = StartWorker("idle", scratch.Path);
        try
        {
            await WaitForCount(Path.Combine(scratch.Path, "worker.idle.count"), 1, 60000, worker);
            var startTicks = Process.GetProcessById(worker.Id).StartTime.ToUniversalTime().Ticks;
            var foreign = WritePending(entry, worker.Id, startTicks);
            ModuleCache.Invalidate(entry, ownMarker);
            Assert.True(File.Exists(entry), "a foreign live marker must still protect the entry");
            Assert.True(File.Exists(foreign));
            Assert.True(File.Exists(ownMarker));

            File.Delete(foreign);
            ModuleCache.Invalidate(entry, ownMarker);
            Assert.False(File.Exists(entry), "excluding the caller's own marker must allow deleting an unprotected entry");
            Assert.True(File.Exists(ownMarker), "Invalidate deleted the caller's own live marker");
        }
        finally
        {
            StopWorker(worker, scratch.Path);
        }
        Assert.Equal(0, await FinishWorker(worker, scratch.Path));
        File.Delete(ownMarker);
    }

    [Fact]
    public async Task Two_concurrent_openers_of_a_corrupt_cached_entry_both_rebuild()
    {
        using var scratch = new Scratch();
        var source = CreateRealModuleSbz(scratch.Path);
        // Repeat with fresh corrupt caches so both openers reliably overlap on the
        // same corrupt entry instead of one finishing its rebuild before the other starts.
        for (var round = 0; round < 10; round++)
        {
            var cache = Path.Combine(scratch.Path, "cache-" + round);
            Directory.CreateDirectory(cache);
            using (var first = ModuleReader.Open(source, cache, 1L))
            {
                Assert.Equal("oracle-test", first.Meta.Id);
            }
            var cached = Directory.EnumerateFiles(cache).Single(p => p.EndsWith(".sb", StringComparison.Ordinal));
            using (var corrupt = new FileStream(cached, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                corrupt.Write(new byte[32], 0, 32); // destroy SQLite header
            }
            using var start = new ManualResetEventSlim(false);
            var a = Task.Run(() => { start.Wait(); using var r = ModuleReader.Open(source, cache, 1L); return r.Meta.Id; });
            var b = Task.Run(() => { start.Wait(); using var r = ModuleReader.Open(source, cache, 1L); return r.Meta.Id; });
            start.Set();
            var results = await Task.WhenAll(a, b);
            Assert.All(results, id => Assert.Equal("oracle-test", id));
            using var db = new SqliteConnection("Data Source=" + cached + ";Mode=ReadOnly;Pooling=False");
            db.Open();
        }
    }

    private static void MakeUndeletable(string entry) =>
        File.SetAttributes(entry, File.GetAttributes(entry) | FileAttributes.ReadOnly);

    private static void MakeDeletable(string entry) =>
        File.SetAttributes(entry, File.GetAttributes(entry) & ~FileAttributes.ReadOnly);

    [Fact]
    public async Task Two_processes_overlap_with_parent_reader_and_child_evictor()
    {
        using var scratch = new Scratch();
        var source = CreateRealModuleSbz(scratch.Path);
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);

        using var worker = StartWorker("evict", scratch.Path);
        try
        {
            await WaitForCount(Path.Combine(scratch.Path, "worker.evict.count"), 5, 60000, worker);
            var before = ReadCount(Path.Combine(scratch.Path, "worker.evict.count"));

            for (var i = 0; i < 60; i++)
            {
                using var reader = ModuleReader.Open(source, cache, 1L);
                Assert.Equal("oracle-test", reader.Meta.Id);
            }

            await WaitForCount(Path.Combine(scratch.Path, "worker.evict.count"), before + 1, 15000);
            File.WriteAllText(Path.Combine(scratch.Path, "worker.done"), "1");
            Assert.Equal(0, await FinishWorker(worker, scratch.Path));
        }
        finally
        {
            StopWorker(worker, scratch.Path);
        }
    }

    [Fact]
    public async Task Two_processes_overlap_with_parent_evictor_and_child_reader()
    {
        using var scratch = new Scratch();
        var source = CreateRealModuleSbz(scratch.Path);
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);

        using var worker = StartWorker("reader", scratch.Path);
        try
        {
            await WaitForCount(Path.Combine(scratch.Path, "worker.reader.count"), 3, 60000, worker);
            var before = ReadCount(Path.Combine(scratch.Path, "worker.reader.count"));

            for (var i = 0; i < 200; i++)
            {
                ModuleCache.Evict(cache, 1L);
            }

            await WaitForCount(Path.Combine(scratch.Path, "worker.reader.count"), before + 1, 15000);
            File.WriteAllText(Path.Combine(scratch.Path, "worker.done"), "1");
            Assert.Equal(0, await FinishWorker(worker, scratch.Path));
        }
        finally
        {
            StopWorker(worker, scratch.Path);
        }
    }

    private static void TryDeleteTestFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void DeletePendingMarkers(string dir)
    {
        foreach (var marker in Directory.EnumerateFiles(dir))
        {
            if (IsStrictMarker(Path.GetFileName(marker)))
            {
                File.Delete(marker);
            }
        }
    }

    private static bool IsStrictMarker(string name)
    {
        var tag = name.LastIndexOf(".pending.", StringComparison.Ordinal);
        if (tag <= 0)
        {
            return false;
        }
        var parts = name[(tag + 9)..].Split('.');
        return parts.Length == 3 &&
            int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
            long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
            parts[2].Length == 32;
    }

    private static long CurrentStartTicks() => Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;

    /// <summary>Publish a strict-format marker atomically (same protocol as ModuleCache).</summary>
    private static string WritePending(string entry, int pid, long startTicks)
    {
        var marker = entry + ".pending." + pid.ToString(CultureInfo.InvariantCulture) + "." +
            startTicks.ToString(CultureInfo.InvariantCulture) + "." + Guid.NewGuid().ToString("N");
        var tmp = marker + ".tmp." + Guid.NewGuid().ToString("N");
        File.WriteAllText(tmp, "");
        File.Move(tmp, marker);
        return marker;
    }

    private static string CreateRealModuleSbz(string dir, string stem = "worker")
    {
        var module = OracleModules.CreateSearchCorpusModule(withFts: false);
        byte[] compressed;
        using (var compressor = new Compressor(19))
        {
            compressed = compressor.Wrap(File.ReadAllBytes(module)).ToArray();
        }
        File.Delete(module);
        return WriteSbzBytes(dir, stem + ".sbz", 0, compressed);
    }

    private static string CreateZstdSbz(string dir, string stem)
    {
        var image = CreateSqliteImage(Path.Combine(dir, stem + ".seed.sb"));
        byte[] compressed;
        using (var compressor = new Compressor(19))
        {
            compressed = compressor.Wrap(image).ToArray();
        }
        return WriteSbzBytes(dir, stem + ".sbz", 0, compressed);
    }

    private static string WriteSbzBytes(string dir, string name, byte codec, byte[] payload)
    {
        var path = Path.Combine(dir, name);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        output.WriteByte((byte)'S');
        output.WriteByte((byte)'B');
        output.WriteByte((byte)'Z');
        output.WriteByte((byte)'1');
        output.WriteByte(codec);
        output.Write(payload, 0, payload.Length);
        return path;
    }

    private static byte[] CreateSqliteImage(string path)
    {
        ModuleReader.EnsureProvider();
        using (var db = new SqliteConnection("Data Source=" + path))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "CREATE TABLE payload(value TEXT NOT NULL); INSERT INTO payload VALUES('" + new string('x', 4096) + "');";
            command.ExecuteNonQuery();
        }
        return File.ReadAllBytes(path);
    }

    /// <summary>
    /// Publish a marker only if the victim still exists before and after the write.
    /// Returns null when the evictor won the check-then-rename-then-delete race, so
    /// that legitimate race is retried rather than reported as a missed-marker failure.
    /// </summary>
    private static string? TryPublishMarkerWhileEntryExists(string victim)
    {
        if (!File.Exists(victim))
        {
            return null;
        }
        var candidate = WritePending(victim, Environment.ProcessId, CurrentStartTicks());
        if (File.Exists(victim))
        {
            return candidate;
        }
        TryDeleteTestFile(candidate);
        return null;
    }

    /// <summary>
    /// Count a handshake round only when a marker landed while the victim still existed.
    /// A landed marker whose victim disappeared is a genuine missed-marker failure and
    /// fails the assertion immediately; only rounds where no marker landed are retried.
    /// </summary>
    private static bool MarkerLandedAndEntrySurvived(string? marker, string victim, string failureMessage)
    {
        if (marker is null)
        {
            return false;
        }
        Assert.True(File.Exists(victim), failureMessage + " (marker: " + marker + ")");
        return true;
    }

    private static string WriteSizedFile(string dir, string name, int size, DateTime modifiedUtc)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[size]);
        File.SetLastWriteTimeUtc(path, modifiedUtc);
        return path;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Cargo.toml")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root with Cargo.toml not found above " + AppContext.BaseDirectory);
    }

    private static readonly object WorkerBuildLock = new();
    private static string? _workerDll;
    private static string? _workerArtifacts;
    private static int _workerExitHooked;

    private static void TryRemoveDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string EnsureWorkerBuilt()
    {
        lock (WorkerBuildLock)
        {
            var root = RepoRoot();
            var workerDir = Path.Combine(root, "dotnet", "tests", "StudyBible.Tests", "workers");
            var project = Path.Combine(workerDir, "ModuleCacheWorker.csproj");
            var source = Path.Combine(workerDir, "ModuleCacheWorker.cs");
            var testBin = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
            var config = Path.GetFileName(Path.GetDirectoryName(testBin)!);
            if (_workerDll != null && File.Exists(_workerDll) &&
                File.GetLastWriteTimeUtc(source) <= File.GetLastWriteTimeUtc(_workerDll))
            {
                return _workerDll;
            }
            // Build into a private artifacts directory under an app-specific subdir of
            // Path.GetTempPath() (which honours TMPDIR), never a lane-specific checkout
            // path. Keep it for the host lifetime so the worker is built once per host;
            // sweep stale (>2 h) directories at start and remove ours on clean exit.
            var artifactRoot = Path.Combine(Path.GetTempPath(), "sbm2-sbcache-worker-artifacts");
            Directory.CreateDirectory(artifactRoot);
            foreach (var stale in Directory.EnumerateDirectories(artifactRoot, "sbcache-worker-*"))
            {
                try
                {
                    if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(stale) > TimeSpan.FromHours(2))
                    {
                        Directory.Delete(stale, recursive: true);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            var artifacts = Path.Combine(artifactRoot, "sbcache-worker-" + Guid.NewGuid().ToString("N"));
            _workerArtifacts = artifacts;
            if (Interlocked.Exchange(ref _workerExitHooked, 1) == 0)
            {
                AppDomain.CurrentDomain.ProcessExit += (_, _) =>
                {
                    var artifacts = _workerArtifacts;
                    if (artifacts != null)
                    {
                        TryRemoveDirectory(artifacts);
                    }
                };
            }
            var build = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            build.ArgumentList.Add("build");
            build.ArgumentList.Add(project);
            build.ArgumentList.Add("-c");
            build.ArgumentList.Add(config);
            build.ArgumentList.Add("--artifacts-path");
            build.ArgumentList.Add(artifacts);
            build.ArgumentList.Add("--nologo");
            using var proc = Process.Start(build) ?? throw new InvalidOperationException("could not build worker process");
            var log = new System.Text.StringBuilder();
            proc.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (log) { log.AppendLine(e.Data); } } };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (log) { log.AppendLine(e.Data); } } };
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            if (!proc.WaitForExit(180000))
            {
                proc.Kill(entireProcessTree: true);
                throw new TimeoutException("worker build exceeded 180 s");
            }
            var output = log.ToString();
            Assert.True(proc.ExitCode == 0, "worker build failed: " + output);
            var binDir = Path.Combine(artifacts, "bin");
            var dll = Directory.Exists(binDir)
                ? Directory.EnumerateFiles(binDir, "ModuleCacheWorker.dll", SearchOption.AllDirectories)
                    .FirstOrDefault(p => File.Exists(Path.ChangeExtension(p, ".runtimeconfig.json")))
                : null;
            Assert.True(dll != null, "worker binary missing: " + output);
            _workerDll = dll;
            return dll;
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, string> WorkerLogs = new();

    private static Process StartWorker(string mode, string dir)
    {
        var dll = EnsureWorkerBuilt();
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = RepoRoot(),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(dll);
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(dir);
        var worker = Process.Start(start) ?? throw new InvalidOperationException("could not start worker process");
        WorkerLogs[worker.Id] = "";
        worker.OutputDataReceived += (_, e) => { if (e.Data != null) { WorkerLogs.AddOrUpdate(worker.Id, e.Data, (_, old) => old + e.Data + "\n"); } };
        worker.ErrorDataReceived += (_, e) => { if (e.Data != null) { WorkerLogs.AddOrUpdate(worker.Id, e.Data, (_, old) => old + e.Data + "\n"); } };
        worker.BeginOutputReadLine();
        worker.BeginErrorReadLine();
        return worker;
    }

    private static int ReadCount(string path)
    {
        try
        {
            return File.Exists(path) && int.TryParse(File.ReadAllText(path), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        }
        catch (IOException)
        {
            return 0; // rename-replace racing a reader; WaitForCount polls
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static async Task WaitForCount(string path, int min, int timeoutMs, Process? worker = null)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (worker != null && worker.HasExited)
            {
                throw new InvalidOperationException("worker exited early: " + WorkerLog(worker.Id));
            }
            if (ReadCount(path) >= min)
            {
                return;
            }
            await Task.Delay(20);
        }
        throw new TimeoutException("worker did not reach " + min + " operations at " + path);
    }

    private static string WorkerLog(int pid) => WorkerLogs.TryGetValue(pid, out var log) ? log : "";

    private static async Task<int> FinishWorker(Process worker, string dir)
    {
        await Task.WhenAny(worker.WaitForExitAsync(), Task.Delay(15000));
        if (!worker.HasExited)
        {
            worker.Kill(entireProcessTree: true);
            throw new TimeoutException("worker process did not exit within 15 s");
        }
        var failure = Path.Combine(dir, "worker.failure");
        Assert.False(File.Exists(failure), "worker failed: " + (File.Exists(failure) ? File.ReadAllText(failure) : "") + " " + WorkerLog(worker.Id));
        return worker.ExitCode;
    }

    private static void StopWorker(Process worker, string dir)
    {
        File.WriteAllText(Path.Combine(dir, "worker.done"), "1");
        try
        {
            if (!worker.WaitForExit(5000))
            {
                worker.Kill(entireProcessTree: true);
                worker.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private sealed class Scratch : IDisposable
    {
        public Scratch()
        {
            Path = System.IO.Path.Combine(AwAuiTestData.NewTempDir(), "sbcache-race-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                {
                    Directory.Delete(Path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
