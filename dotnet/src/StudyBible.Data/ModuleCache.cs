using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using StudyBible.Core;
using ZstdSharp;

namespace StudyBible.Data;

/// <summary>
/// Bounded disk cache of unpacked .sbz modules (ADR 0039): content-keyed, atomically
/// written, regenerable. LRU eviction keeps one cache directory within the budget;
/// entries in the caller's keep set or protected by a live pending marker from a reader
/// that has not opened them yet are never evicted. Cross-process safety is cooperative:
/// only .NET readers using this implementation write pending markers (Rust cache.rs and
/// pre-fix processes do not), so those must not share a cache directory with it. The
/// gate is best-effort and never fails an open; live markers are re-checked before
/// every deletion, so protection does not depend on holding the gate. Marker creation
/// is itself best-effort: on a read-only/full cache directory an entry may be published
/// without a marker, in which case ModuleReader.Open rebuilds once if SQLite cannot open it.
/// </summary>
public static class ModuleCache
{
    /// <summary>Default budget of one cache directory (Rust DEFAULT_BUDGET).</summary>
    public const long DefaultBudgetBytes = 400L << 20;

    /// <summary>Temporary files of crashed writers older than this many seconds are removed.</summary>
    public const long StaleTmpSeconds = 3600;

    private const string PendingTag = ".pending.";
    private const string TmpTag = ".tmp.";
    private const string MarkerCoarsePattern = "*.pending.*";
    /// <summary>GC bound for markers of writers whose process cannot be inspected.</summary>
    private const long MarkerGcSeconds = 3600;

    /// <summary>Win32 cache paths are case-insensitive; Unix paths are case-sensitive.</summary>
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly object[] DirectoryLocks = CreateDirectoryLocks();
    private static readonly object PinLock = new();
    private static readonly HashSet<string> Pinned = new(PathComparer);
    private static readonly HashSet<string> LegacyMarkers = new(StringComparer.Ordinal);
    private static int _cleanupHooked;

    private static object[] CreateDirectoryLocks()
    {
        var locks = new object[64];
        for (var i = 0; i < locks.Length; i++)
        {
            locks[i] = new object();
        }
        return locks;
    }

    private static object LockFor(string dir) =>
        DirectoryLocks[(uint)Path.GetFullPath(dir).GetHashCode(StringComparison.Ordinal) % DirectoryLocks.Length];

    public static string DefaultDirectoryFor(string source) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source)) ?? ".", ".sbcache");

    /// <summary>Path of the cached .sb identity for a .sbz source (first 128 bits of BLAKE3, streamed in 64 KiB blocks).</summary>
    public static string CachedPath(string source, string cacheDirectory)
    {
        using var input = File.OpenRead(source);
        var digest = HashStream(input);
        var key = Convert.ToHexString(digest, 0, 16).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(source);
        return Path.Combine(cacheDirectory, stem + "-" + key + ".sb");
    }

    private static byte[] HashStream(Stream stream)
    {
        var hasher = Blake3Hasher.Create();
        var buffer = new byte[64 * 1024];
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hasher.Update(buffer.AsSpan(0, n));
        }
        var digest = new byte[32];
        hasher.Finalize(digest);
        return digest;
    }

    /// <summary>
    /// Stream-unpack source into the cache when needed, pin the entry against
    /// eviction, trim the directory to the budget and return the readable .sb path.
    /// Eviction failures never fail the open; marker creation is best-effort (a
    /// marker-less entry is rebuilt once by ModuleReader.Open if SQLite cannot open it).
    /// Prefer the overload returning
    /// <c>out IDisposable pending</c> so callers release their own marker once the
    /// .sb is open. Legacy overloads keep their own marker until process exit (tracked
    /// for cleanup up to a bounded cap; any excess is collected by the dead-writer
    /// sweep after the process exits) and are meant for tools/tests, not hot paths.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string EnsureUnpacked(string source, string cacheDirectory)
        => EnsureUnpacked(source, cacheDirectory, DefaultBudgetBytes);

    /// <inheritdoc cref="EnsureUnpacked(string, string)"/>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static string EnsureUnpacked(string source, string cacheDirectory, long budgetBytes)
    {
        var path = EnsureUnpacked(source, cacheDirectory, budgetBytes, out var pending);
        TrackLegacyMarker(((PendingMarker)pending).Marker);
        return path;
    }

    /// <summary>Same as <see cref="EnsureUnpacked(string, string)"/>, returning the
    /// disposable that clears exactly this opener's pending marker once opened.</summary>
    public static string EnsureUnpacked(string source, string cacheDirectory, out IDisposable pending)
        => EnsureUnpacked(source, cacheDirectory, DefaultBudgetBytes, out pending);

    /// <inheritdoc cref="EnsureUnpacked(string, string, out IDisposable)"/>
    public static string EnsureUnpacked(string source, string cacheDirectory, long budgetBytes, out IDisposable pending)
    {
        var path = EnsureUnpacked(source, cacheDirectory, budgetBytes, out _, out var marker);
        pending = new PendingMarker(marker);
        return path;
    }

    /// <summary>Clear exactly one pending marker (only the caller's own).</summary>
    public static void ReleasePending(string pendingMarker) => TryDelete(pendingMarker);

    /// <summary>Clear exactly one pending marker (called by the consuming open).</summary>
    internal static void ReleasePendingMarker(string? marker) => TryDelete(marker);

    private static void TrackLegacyMarker(string? marker)
    {
        if (marker is null)
        {
            return;
        }
        lock (PinLock)
        {
            // Bound the tracked set; untracked legacy markers are still collected by the
            // dead-writer sweep after process exit.
            if (LegacyMarkers.Count < 64)
            {
                LegacyMarkers.Add(marker);
            }
        }
        if (Interlocked.Exchange(ref _cleanupHooked, 1) == 0)
        {
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                lock (PinLock)
                {
                    foreach (var legacy in LegacyMarkers)
                    {
                        TryDelete(legacy);
                    }
                    LegacyMarkers.Clear();
                }
            };
        }
    }

    private sealed class PendingMarker : IDisposable
    {
        private string? _marker;
        public PendingMarker(string? marker) => _marker = marker;
        public string? Marker => _marker;
        public void Dispose() => ReleasePendingMarker(Interlocked.Exchange(ref _marker, null));
    }

    /// <summary>
    /// Drop an invalid cached entry under the gate. Never deletes an entry protected by
    /// another live opener's marker; clears only dead markers of the entry that was
    /// actually removed. <paramref name="excludeMarker"/> is the caller's own marker,
    /// ignored when checking whether another opener still protects the entry.
    /// </summary>
    public static void Invalidate(string cachedPath, string? excludeMarker = null)
    {
        var dir = Path.GetDirectoryName(cachedPath);
        if (dir == null)
        {
            return;
        }
        using var gate = AcquireCacheGate(dir, 150);
        DeleteDeadMarkersFor(dir, cachedPath, excludeMarker);
        if (IsProtectedNow(dir, cachedPath, excludeMarker))
        {
            return;
        }
        // Only touch markers once the entry itself is gone, and only those whose
        // writer is dead: a publisher whose gate wait expired may have created a
        // live marker for a fresh copy between the check above and this delete.
        if (TryDelete(cachedPath))
        {
            DeleteDeadMarkersFor(dir, cachedPath);
        }
    }

    /// <summary>Content fingerprint (length + BLAKE3 digest) of a cached entry, or null when unreadable.</summary>
    internal static string? TryFingerprint(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            return TryFingerprint(input);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Content fingerprint of an already-open stream. A retained handle keeps identifying
    /// the bytes SQLite failed on even after another process unlinks and replaces the path.
    /// </summary>
    internal static string? TryFingerprint(Stream input)
    {
        try
        {
            input.Position = 0;
            var digest = HashStream(input);
            return input.Length.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToHexString(digest);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Open a read handle to a reused entry before SQLite opens it (best effort).</summary>
    internal static FileStream? OpenForFingerprint(string path)
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Drop an entry proven corrupt by a failed SQLite open even when another opener
    /// still holds a live marker on the same bytes (no opener can succeed on them).
    /// The content fingerprint from the failure is re-checked under the gate so a
    /// freshly published replacement is never removed (reuse can Touch the mtime,
    /// so timestamps cannot identify the corrupt bytes). Live markers stay intact
    /// and expire when their writers exit.
    /// </summary>
    internal static void InvalidateCorrupt(string cachedPath, string fingerprint)
    {
        var dir = Path.GetDirectoryName(cachedPath);
        if (dir == null)
        {
            return;
        }
        using var gate = AcquireCacheGate(dir, 150);
        bool deleted;
        try
        {
            var current = TryFingerprint(cachedPath);
            deleted = current is null && !File.Exists(cachedPath);
            if (!deleted && current == fingerprint)
            {
                deleted = TryDelete(cachedPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (deleted)
        {
            DeleteDeadMarkersFor(dir, cachedPath);
        }
    }

    /// <inheritdoc cref="EnsureUnpacked(string, string)"/>
    internal static string EnsureUnpacked(
        string source, string cacheDirectory, long budgetBytes, out bool reusedExisting, out string? pendingMarker)
    {
        reusedExisting = false;
        pendingMarker = null;
        using (var probe = File.OpenRead(source))
        {
            if (!Sbz.IsSbz(probe))
            {
                return source;
            }
        }

        try
        {
            Directory.CreateDirectory(cacheDirectory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new IOException("module cache directory is not writable: " + cacheDirectory, e);
        }

        var target = CachedPath(source, cacheDirectory);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            string? tmp = null;
            var handedOut = false;
            try
            {
                // Unpacking always happens outside the gate: Evict never touches .tmp. files.
                if (!File.Exists(target))
                {
                    tmp = PrepareTmp(source, target);
                }
                using (AcquireCacheGate(cacheDirectory, 250))
                {
                    if (File.Exists(target))
                    {
                        TryDelete(tmp);
                        tmp = null;
                        reusedExisting = true;
                        // Best-effort marker: a read-only/full cache directory cannot
                        // create it, but an existing entry can still be reused as before
                        // (ModuleReader's rebuild-once backstop remains in place).
                        pendingMarker = CreatePending(target);
                        Touch(target);
                    }
                    else
                    {
                        if (tmp is null)
                        {
                            // Target vanished before we entered the gate: retry, still outside the gate.
                            continue;
                        }
                        // Publish the marker before the .sb so Evict normally never sees
                        // an unprotected entry. If the cache directory cannot create even a
                        // marker (quota, read-only, unreadable start time), fall back to
                        // pre-fix best-effort publishing rather than failing the open.
                          pendingMarker = CreatePending(target);
                        Publish(tmp, target, cacheDirectory);
                        tmp = null;
                        reusedExisting = false;
                    }
                    PinAndTrim(target, budgetBytes);
                }
                if (File.Exists(target))
                {
                    handedOut = true;
                    return target;
                }
            }
            finally
            {
                if (!handedOut)
                {
                    ReleasePendingMarker(pendingMarker);
                    pendingMarker = null;
                }
                TryDelete(tmp);
            }
        }
        throw new CacheEntryVanishedException(target);
    }

    /// <summary>Raised when a cached entry is repeatedly evicted before it can be returned.</summary>
    internal sealed class CacheEntryVanishedException : IOException
    {
        public CacheEntryVanishedException(string path)
            : base("module cache entry disappeared before it could be opened: " + path)
        {
        }
    }

    private static string PrepareTmp(string source, string target)
    {
        var tmp = target + ".tmp." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
            {
                Sbz.Unpack(input, output);
                output.Flush(flushToDisk: true);
            }
            ValidateSqliteImage(tmp);
            return tmp;
        }
        catch (Exception e) when (e is ZstdException or EndOfStreamException)
        {
            // ZstdSharp throws its own type outside the IOException tree and a
            // bare EndOfStreamException on truncation; both are a corrupt module.
            TryDelete(tmp);
            throw new InvalidDataException("module: corrupt compressed stream: " + e.Message, e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
            throw new IOException("module cache directory is not writable: " + (Path.GetDirectoryName(target) ?? "."), e);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static void Publish(string tmp, string target, string cacheDirectory)
    {
        try
        {
            File.Move(tmp, target);
        }
        catch (IOException) when (File.Exists(target))
        {
            TryDelete(tmp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
            throw new IOException("module cache directory is not writable: " + cacheDirectory, e);
        }
        Touch(target);
    }

    /// <summary>
    /// Best-effort advisory gate serializing publish/touch against Evict's scan+delete
    /// for one cache directory: a striped in-process monitor plus a stable .sb-lock file
    /// (exclusive flock on Unix, exclusive share mode on Windows). Contention or a
    /// read-only directory never fails an open; pending markers remain the correctness
    /// guarantee. Never delete .sb-lock: concurrent processes must lock the same inode.
    /// </summary>
    private static CacheGate? AcquireCacheGate(string dir, int waitMs)
    {
        object gate;
        try
        {
            gate = LockFor(dir);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        var entered = false;
        var transfer = false;
        try
        {
            entered = Monitor.TryEnter(gate, waitMs);
            if (!entered)
            {
                return null;
            }
            var path = Path.Combine(dir, ".sb-lock");
            var deadline = Environment.TickCount64 + (uint)waitMs;
            while (true)
            {
                try
                {
                    var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
                    transfer = true;
                    return new CacheGate(file, gate);
                }
                catch (IOException)
                {
                    if (Environment.TickCount64 >= deadline)
                    {
                        return null;
                    }
                    Thread.Sleep(1);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    return null;
                }
            }
        }
        catch (ThreadInterruptedException)
        {
            return null;
        }
        finally
        {
            if (entered && !transfer)
            {
                Monitor.Exit(gate);
            }
        }
    }

    private sealed class CacheGate : IDisposable
    {
        private readonly object _gate;
        private FileStream? _file;
        private int _disposed;

        public CacheGate(FileStream file, object gate)
        {
            _file = file;
            _gate = gate;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }
            try
            {
                _file?.Dispose();
            }
            finally
            {
                _file = null;
                Monitor.Exit(_gate);
            }
        }
    }

    /// <summary>
    /// Mark an entry as published and not yet consumed by its reader. All state (target,
    /// process id, start ticks, unique id) lives in the marker name and the marker is
    /// published by an atomic rename, so no reader can ever observe a partial marker.
    /// Returns null when the cache directory refuses the write (never publishes empty).
    /// </summary>
    private static string? CreatePending(string target)
    {
        var pid = Environment.ProcessId;
        var startTicks = CurrentStartTicks();
        if (startTicks <= 0)
        {
            return null; // never publish a marker the parser would reject
        }
        var marker = target + PendingTag + pid.ToString(CultureInfo.InvariantCulture) + "." +
            startTicks.ToString(CultureInfo.InvariantCulture) + "." + Guid.NewGuid().ToString("N");
        var tmp = marker + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
            }
            File.Move(tmp, marker);
            return marker;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
            return null;
        }
    }

    private static long CurrentStartTicks()
    {
        try
        {
            return Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks;
        }
        catch (Exception e) when (e is Win32Exception or NotSupportedException or PlatformNotSupportedException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Strict marker suffix: .pending.&lt;pid&gt;.&lt;startTicks&gt;.&lt;32 lowercase hex&gt;.</summary>
    private static bool TryParseMarker(string name, out string targetName, out int pid, out long startTicks)
    {
        targetName = "";
        pid = 0;
        startTicks = 0;
        var tag = name.LastIndexOf(PendingTag, StringComparison.Ordinal);
        if (tag <= 0)
        {
            return false;
        }
        var suffix = name.AsSpan(tag + PendingTag.Length);
        var firstDot = suffix.IndexOf('.');
        if (firstDot <= 0)
        {
            return false;
        }
        var tail = suffix[(firstDot + 1)..];
        var secondDot = tail.IndexOf('.');
        if (secondDot <= 0)
        {
            return false;
        }
        var ticksSpan = tail[..secondDot];
        var guidSpan = tail[(secondDot + 1)..];
        if (guidSpan.Length != 32)
        {
            return false;
        }
        foreach (var c in guidSpan)
        {
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')))
            {
                return false;
            }
        }
        return int.TryParse(suffix[..firstDot], NumberStyles.None, CultureInfo.InvariantCulture, out pid) &&
            pid > 0 &&
            long.TryParse(ticksSpan, NumberStyles.None, CultureInfo.InvariantCulture, out startTicks) &&
            startTicks > 0 &&
            (targetName = name[..tag]).Length > 0;
    }

    private static bool IsLiveProcess(int pid, long startTicks, DateTime markerModified, DateTime now)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return Math.Abs(process.StartTime.ToUniversalTime().Ticks - startTicks) <= TimeSpan.FromSeconds(2).Ticks;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false; // PID not running or exited
        }
        catch (Exception e) when (e is Win32Exception or NotSupportedException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            // Cannot inspect this writer: stay conservative for a bounded GC window
            // rather than deleting under a live reader or pinning forever.
            var age = now - markerModified;
            return (age < TimeSpan.Zero ? TimeSpan.Zero : age) <= TimeSpan.FromSeconds(MarkerGcSeconds);
        }
    }

    /// <summary>
    /// A marker-shaped file contains ".pending." with a non-empty suffix and is not a
    /// cached .sb entry (whose name may itself contain ".pending." or ".tmp.").
    /// In-flight marker temps (<marker>.tmp.<guid>) have ".tmp." after the marker's
    /// ".pending." tag, so they are excluded without hiding markers whose target name
    /// contains ".tmp.". Unparseable marker-shaped strays are swept by Evict.
    /// </summary>
    private static bool IsMarkerShaped(string name)
    {
        var tag = name.LastIndexOf(PendingTag, StringComparison.Ordinal);
        if (tag <= 0 || tag + PendingTag.Length >= name.Length ||
            name.EndsWith(".sb", StringComparison.Ordinal))
        {
            return false;
        }
        var tmp = name.LastIndexOf(TmpTag, StringComparison.Ordinal);
        return tmp < 0 || name.IndexOf(PendingTag, tmp, StringComparison.Ordinal) >= 0;
    }

    /// <summary>
    /// Recognise temp files written by PrepareTmp (&lt;target&gt;.sb.tmp.&lt;id&gt;) or
    /// CreatePending (&lt;marker&gt;.tmp.&lt;guid&gt;): their ".tmp." tag comes after the
    /// entry's ".sb" or after its ".pending." tag. A cached entry whose stem contains
    /// ".tmp." puts that tag before ".sb", so it is never mistaken for a temp file.
    /// Outputs the target entry the temp belongs to.
    /// </summary>
    private static bool TryResolveTemp(string name, string dir, out string target)
    {
        target = "";
        var tmp = name.LastIndexOf(TmpTag, StringComparison.Ordinal);
        if (tmp <= 0)
        {
            return false;
        }
        var prefix = name.AsSpan(..tmp);
        var pending = name.LastIndexOf(PendingTag, StringComparison.Ordinal);
        if (pending >= 0 && pending < tmp &&
            TryParseMarker(prefix.ToString(), out var targetName, out _, out _))
        {
            target = Path.Combine(dir, targetName);
            return true;
        }
        // An unparseable .pending. before .tmp. belongs to an unpack temp whose entry
        // name happens to contain .pending.; fall through to the .sb resolution below.
        var sb = name.LastIndexOf(".sb", StringComparison.Ordinal);
        if (sb < 0 || tmp < sb)
        {
            return false;
        }
        target = Path.Combine(dir, prefix.ToString());
        return true;
    }

    /// <summary>
    /// Coarse pattern matching every marker name (only * and ? are wildcards in .NET's
    /// Win32 matcher); exact entry names are filtered by ordinal prefix in managed code
    /// so '[', ']', '*', '?' in module names work on every platform.
    /// </summary>
    private static IEnumerable<string> EnumerateMarkersFor(string dir, string prefix, string? excludeMarker = null)
    {
        foreach (var path in Directory.EnumerateFiles(dir, MarkerCoarsePattern))
        {
            var name = Path.GetFileName(path);
            if (!IsMarkerShaped(name) ||
                !name.StartsWith(prefix, PathComparison) ||
                string.Equals(path, excludeMarker, PathComparison))
            {
                continue;
            }
            yield return path;
        }
    }

    /// <summary>Fresh scan of live markers for one entry, immediately before a delete.</summary>
    private static bool IsProtectedNow(string dir, string entryPath, string? excludeMarker = null)
    {
        var prefix = MarkerPrefix(entryPath);
        try
        {
            foreach (var path in EnumerateMarkersFor(dir, prefix, excludeMarker))
            {
                if (TryParseMarker(Path.GetFileName(path), out _, out var pid, out var startTicks) &&
                    IsLiveProcess(pid, startTicks, File.GetLastWriteTimeUtc(path), DateTime.UtcNow))
                {
                    return true;
                }
            }
        }
        catch (IOException)
        {
            return true; // cannot prove unprotected: conservative
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        return false;
    }

    private static string MarkerPrefix(string cachedPath) => Path.GetFileName(cachedPath) + PendingTag;

    private static void DeleteDeadMarkersFor(string dir, string cachedPath, string? excludeMarker = null)
    {
        try
        {
            var prefix = MarkerPrefix(cachedPath);
            foreach (var path in EnumerateMarkersFor(dir, prefix, excludeMarker))
            {
                var name = Path.GetFileName(path);
                if (!TryParseMarker(name, out _, out var pid, out var startTicks) ||
                    !IsLiveProcess(pid, startTicks, File.GetLastWriteTimeUtc(path), DateTime.UtcNow))
                {
                    TryDelete(path);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Mark an entry as recently used (LRU order is the modification time).</summary>
    public static void Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Remove least recently used entries until the directory fits the budget
    /// (mirrors Rust cache::evict). Temp files written by PrepareTmp or CreatePending
    /// older than <see cref="StaleTmpSeconds"/> seconds are deleted when their target
    /// has no live marker, then skipped; cached entry names with an inner ".tmp." are
    /// never treated as temp files; markers of
    /// dead writers are collected; entries in <paramref name="keep"/> or protected by
    /// a live pending marker are never removed, so the result may exceed the budget;
    /// files that cannot be removed are skipped; unparseable/foreign marker-shaped files
    /// are swept too. Every candidate is re-checked for live markers immediately before
    /// deletion (the gate is best-effort, so a publisher may have created its marker
    /// mid-pass). Returns the cached bytes left; a missing directory returns 0. Gate
    /// contention never fails an open.
    /// </summary>
    public static long Evict(string dir, long budgetBytes, ISet<string>? keep = null)
    {
        try
        {
            if (!Directory.Exists(dir))
            {
                return 0;
            }
            using var gate = AcquireCacheGate(dir, 150);
            return EvictCore(dir, budgetBytes, keep);
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Index of marker-shaped file names in one cache directory. Built from a single
    /// listing and refreshed with one *.pending.* enumeration when the directory stamp
    /// changes or every 16 own deletions, so the per-delete live-marker re-check never
    /// enumerates the directory per deletion. An enumeration failure degrades to
    /// conservatively keeping the previous index and skipping deletions.
    /// </summary>
    private sealed class MarkerSet
    {
        private readonly string _dir;
        private readonly Dictionary<string, List<string>> _byTarget = new(PathComparer);
        private readonly HashSet<string> _paths = new(PathComparer);
        private bool _degraded;

        public MarkerSet(string dir) => _dir = dir;

        public void Refresh(IEnumerable<string>? snapshot)
        {
            var seen = new HashSet<string>(PathComparer);
            if (snapshot is null)
            {
                try
                {
                    foreach (var path in Directory.EnumerateFiles(_dir, MarkerCoarsePattern))
                    {
                        if (IsMarkerShaped(Path.GetFileName(path)))
                        {
                            seen.Add(path);
                        }
                    }
                }
                catch (IOException)
                {
                    _degraded = true;
                    return;
                }
                catch (UnauthorizedAccessException)
                {
                    _degraded = true;
                    return;
                }
            }
            else
            {
                foreach (var path in snapshot)
                {
                    if (IsMarkerShaped(Path.GetFileName(path)))
                    {
                        seen.Add(path);
                    }
                }
            }

            _degraded = false;
            _paths.IntersectWith(seen);
            foreach (var list in _byTarget.Values)
            {
                list.RemoveAll(p => !seen.Contains(p));
            }
            foreach (var path in seen)
            {
                if (!_paths.Add(path))
                {
                    continue;
                }
                var name = Path.GetFileName(path);
                var tag = name.LastIndexOf(PendingTag, StringComparison.Ordinal);
                var target = Path.Combine(_dir, name[..tag]);
                if (!_byTarget.TryGetValue(target, out var list))
                {
                    list = new List<string>();
                    _byTarget.Add(target, list);
                }
                list.Add(path);
            }
        }

        public bool HasLiveMarker(string target, DateTime now)
        {
            if (_degraded)
            {
                return true; // cannot prove unprotected: keep the old index and skip deletions
            }
            if (!_byTarget.TryGetValue(target, out var list))
            {
                return false;
            }
            foreach (var path in list)
            {
                try
                {
                    if (TryParseMarker(Path.GetFileName(path), out _, out var pid, out var startTicks) &&
                        IsLiveProcess(pid, startTicks, File.GetLastWriteTimeUtc(path), now))
                    {
                        return true;
                    }
                }
                catch (IOException)
                {
                    return true; // cannot prove unprotected: conservative
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Delete dead and unparseable/foreign marker-shaped files, in place.</summary>
        public void SweepDead(DateTime now)
        {
            foreach (var target in new List<string>(_byTarget.Keys))
            {
                DeleteDeadMarkers(target, now);
            }
        }

        /// <summary>Collect dead markers of one entry, in place.</summary>
        public void DeleteDeadMarkers(string target, DateTime now)
        {
            if (!_byTarget.TryGetValue(target, out var list))
            {
                return;
            }
            for (var i = list.Count - 1; i >= 0; i--)
            {
                var path = list[i];
                if (IsDeadMarker(path, now) && TryDelete(path))
                {
                    list.RemoveAt(i);
                    _paths.Remove(path);
                }
            }
            if (list.Count == 0)
            {
                _byTarget.Remove(target);
            }
        }

        private static bool IsDeadMarker(string path, DateTime now)
        {
            var name = Path.GetFileName(path);
            if (!TryParseMarker(name, out _, out var pid, out var startTicks))
            {
                return true; // stray or foreign marker-shaped file
            }
            try
            {
                return !IsLiveProcess(pid, startTicks, File.GetLastWriteTimeUtc(path), now);
            }
            catch (IOException)
            {
                return false; // conservative: cannot prove dead
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private static long TryDirStamp(string dir)
    {
        try
        {
            return Directory.GetLastWriteTimeUtc(dir).Ticks;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static long EvictCore(string dir, long budgetBytes, ISet<string>? keep)
    {
        var now = DateTime.UtcNow;
        List<string> files;
        try
        {
            files = new List<string>(Directory.EnumerateFiles(dir));
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }

        var markers = new MarkerSet(dir);
        markers.Refresh(files);
        markers.SweepDead(now);

        var entries = new List<(DateTime Modified, long Length, string Path)>();
        foreach (var path in files)
        {
            var name = Path.GetFileName(path);
            if (IsMarkerShaped(name))
            {
                continue;
            }
            DateTime modified;
            long length;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    continue;
                }
                modified = info.LastWriteTimeUtc;
                length = info.Length;
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            if (TryResolveTemp(name, dir, out var tempTarget))
            {
                if ((now - modified).TotalSeconds > StaleTmpSeconds &&
                    !markers.HasLiveMarker(tempTarget, now))
                {
                    TryDelete(path);
                }
                continue;
            }
            if (string.Equals(Path.GetExtension(path), ".sb", StringComparison.Ordinal))
            {
                entries.Add((modified, length, path));
            }
        }
        long total = 0;
        foreach (var e in entries)
        {
            total += e.Length;
        }
        entries.Sort(static (x, y) => x.Modified.CompareTo(y.Modified));
        long? dirStamp = TryDirStamp(dir);
        var deletesSinceMarkerScan = 0;
        foreach (var (modified, length, path) in entries)
        {
            if (total <= budgetBytes)
            {
                break;
            }
            if (keep != null && keep.Contains(path))
            {
                continue;
            }
            // Re-check live markers immediately before deleting: a publisher whose
            // gate wait expired may have created its marker after our snapshot.
            // Refresh the index when the directory stamp changed or every 16 deletes
            // (bounds staleness on coarse-mtime filesystems), never once per delete.
            var stamp = TryDirStamp(dir);
            if (deletesSinceMarkerScan >= 16 || stamp != dirStamp)
            {
                dirStamp = stamp; // observed before the scan, so a concurrent change stays visible
                markers.Refresh(null);
                deletesSinceMarkerScan = 0;
            }
            if (markers.HasLiveMarker(path, now))
            {
                continue;
            }
            var beforeDelete = TryDirStamp(dir);
            if (TryDelete(path))
            {
                total -= length;
                deletesSinceMarkerScan++;
                var beforeCleanup = TryDirStamp(dir);
                markers.DeleteDeadMarkers(path, now);
                // Acknowledge the stamp sampled before our own cleanup so dead-marker
                // deletion does not trigger an extra scan; a publisher's change between
                // the scan stamp and our delete still forces a rescan next iteration.
                dirStamp = beforeCleanup;
                if (beforeDelete != stamp)
                {
                    dirStamp = null;
                }
            }
        }
        return total;
    }

    /// <summary>
    /// Reject a truncated payload before it enters the cache: brotli streams end
    /// silently on truncation, so the unpacked bytes are checked against the SQLite
    /// header (page size x page count must fit the file).
    /// </summary>
    private static void ValidateSqliteImage(string path)
    {
        var length = new FileInfo(path).Length;
        Span<byte> head = stackalloc byte[100];
        using (var f = File.OpenRead(path))
        {
            if (f.Read(head) < 100)
            {
                throw new InvalidDataException("module: payload smaller than the SQLite header");
            }
        }
        var magic = "SQLite format 3\0"u8;
        if (!head[..16].SequenceEqual(magic))
        {
            throw new InvalidDataException("module: payload is not a SQLite image");
        }
        long pageSize = (head[16] << 8) | head[17];
        if (pageSize == 1)
        {
            pageSize = 65536;
        }
        long pageCount = ((long)head[28] << 24) | ((long)head[29] << 16) | ((long)head[30] << 8) | head[31];
        if (pageCount > 0 && pageSize * pageCount > length)
        {
            throw new InvalidDataException($"module: truncated payload, SQLite header expects {pageSize * pageCount} bytes, file has {length}");
        }
    }

    /// <summary>
    /// Pin the entry and trim its directory under the caller's cache gate. PinLock is
    /// held only for the Pinned set, never across a cross-process gate wait.
    /// </summary>
    private static void PinAndTrim(string target, long budgetBytes)
    {
        HashSet<string> snapshot;
        lock (PinLock)
        {
            Pinned.Add(target);
            snapshot = new HashSet<string>(Pinned, PathComparer);
        }
        var dir = Path.GetDirectoryName(target);
        if (dir == null)
        {
            return;
        }
        try
        {
            EvictCore(dir, budgetBytes, snapshot);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return true;
        }
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
