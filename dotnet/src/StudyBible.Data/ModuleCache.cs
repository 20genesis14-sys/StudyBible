using System;
using System.Collections.Generic;
using System.IO;
using StudyBible.Core;
using ZstdSharp;

namespace StudyBible.Data;

/// <summary>
/// Bounded disk cache of unpacked .sbz modules (mirrors cache.rs, ADR 0039):
/// content-keyed, atomically written, regenerable. LRU eviction keeps one cache
/// directory within the budget; entries pinned by this process are never evicted.
/// </summary>
public static class ModuleCache
{
    /// <summary>Default budget of one cache directory (Rust DEFAULT_BUDGET).</summary>
    public const long DefaultBudgetBytes = 400L << 20;

    /// <summary>Temporary files of crashed writers older than this many seconds are removed.</summary>
    public const long StaleTmpSeconds = 3600;

    private static readonly object PinLock = new();
    private static readonly HashSet<string> Pinned = new(StringComparer.Ordinal);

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
    /// Eviction failures never fail the open.
    /// </summary>
    public static string EnsureUnpacked(string source, string cacheDirectory)
        => EnsureUnpacked(source, cacheDirectory, DefaultBudgetBytes);

    /// <inheritdoc cref="EnsureUnpacked(string, string)"/>
    public static string EnsureUnpacked(string source, string cacheDirectory, long budgetBytes)
        => EnsureUnpacked(source, cacheDirectory, budgetBytes, out _);

    internal static string EnsureUnpacked(string source, string cacheDirectory, out bool reusedExisting)
        => EnsureUnpacked(source, cacheDirectory, DefaultBudgetBytes, out reusedExisting);

    /// <inheritdoc cref="EnsureUnpacked(string, string)"/>
    internal static string EnsureUnpacked(string source, string cacheDirectory, long budgetBytes, out bool reusedExisting)
    {
        reusedExisting = false;
        using (var probe = File.OpenRead(source))
        {
            if (!Sbz.IsSbz(probe))
            {
                return source;
            }
        }

        var target = CachedPath(source, cacheDirectory);
        reusedExisting = File.Exists(target);
        if (!reusedExisting)
        {
            var tmp = target + ".tmp." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                using (var input = File.OpenRead(source))
                using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
                {
                    Sbz.Unpack(input, output);
                    output.Flush(flushToDisk: true);
                }
                ValidateSqliteImage(tmp);
                try
                {
                    File.Move(tmp, target);
                }
                catch (IOException) when (File.Exists(target))
                {
                    TryDelete(tmp);
                }
            }
            catch (Exception e) when (e is ZstdException or EndOfStreamException)
            {
                // ZstdSharp throws its own type outside the IOException tree and a
                // bare EndOfStreamException on truncation; both are a corrupt module.
                TryDelete(tmp);
                throw new InvalidDataException("module: corrupt compressed stream: " + e.Message, e);
            }
            catch (InvalidDataException)
            {
                TryDelete(tmp);
                throw;
            }
            catch (IOException e)
            {
                TryDelete(tmp);
                throw new IOException("module cache directory is not writable: " + cacheDirectory, e);
            }
            catch (UnauthorizedAccessException e)
            {
                TryDelete(tmp);
                throw new IOException("module cache directory is not writable: " + cacheDirectory, e);
            }
            catch
            {
                TryDelete(tmp);
                throw;
            }
        }
        else
        {
            Touch(target);
        }

        PinAndTrim(target, budgetBytes);
        return target;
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
    /// (mirrors Rust cache::evict). Names containing ".tmp." older than
    /// <see cref="StaleTmpSeconds"/> seconds are deleted, then skipped; entries in
    /// <paramref name="keep"/> are never removed, so the result may exceed the
    /// budget; files that cannot be removed are skipped. Returns the cached bytes
    /// left; a missing directory returns 0.
    /// </summary>
    public static long Evict(string dir, long budgetBytes, ISet<string>? keep = null)
    {
        try
        {
            if (!Directory.Exists(dir))
            {
                return 0;
            }
            var now = DateTime.UtcNow;
            var entries = new List<(DateTime Modified, long Length, string Path)>();
            foreach (var path in Directory.EnumerateFiles(dir))
            {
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
                var name = Path.GetFileName(path);
                if (name.Contains(".tmp.", StringComparison.Ordinal))
                {
                    if ((now - modified).TotalSeconds > StaleTmpSeconds)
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
                if (TryDelete(path))
                {
                    total -= length;
                }
            }
            return total;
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

    private static void PinAndTrim(string target, long budgetBytes)
    {
        lock (PinLock)
        {
            Pinned.Add(target);
            var snapshot = new HashSet<string>(Pinned, StringComparer.Ordinal);
            var dir = Path.GetDirectoryName(target);
            if (dir != null)
            {
                Evict(dir, budgetBytes, snapshot);
            }
        }
    }

    private static bool TryDelete(string path)
    {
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
