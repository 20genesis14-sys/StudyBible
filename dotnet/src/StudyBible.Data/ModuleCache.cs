using System;
using System.IO;
using System.Security.Cryptography;

namespace StudyBible.Data;

/// <summary>
/// Minimal streamed .sbz disk cache for the pilot: content-keyed, atomically
/// written, regenerable. LRU eviction of cache.rs is intentionally outside M4.
/// </summary>
public static class ModuleCache
{
    public static string DefaultDirectoryFor(string source) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source)) ?? ".", ".sbcache");

    /// <summary>Path of the cached .sb identity for a .sbz source (first 128 bits of SHA-256).</summary>
    public static string CachedPath(string source, string cacheDirectory)
    {
        using var input = File.OpenRead(source);
        using var sha = SHA256.Create();
        var digest = sha.ComputeHash(input);
        var key = Convert.ToHexString(digest, 0, 16).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(source);
        return Path.Combine(cacheDirectory, stem + "-" + key + ".sb");
    }

    /// <summary>Stream-unpack source into the cache when needed and return the readable .sb path.</summary>
    public static string EnsureUnpacked(string source, string cacheDirectory)
    {
        using (var probe = File.OpenRead(source))
        {
            if (!Sbz.IsSbz(probe))
            {
                return source;
            }
        }

        var target = CachedPath(source, cacheDirectory);
        if (File.Exists(target))
        {
            return target;
        }

        Directory.CreateDirectory(cacheDirectory);
        var tmp = target + ".tmp." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.SequentialScan))
            {
                Sbz.Unpack(input, output);
                output.Flush(flushToDisk: true);
            }
            try
            {
                File.Move(tmp, target);
            }
            catch (IOException) when (File.Exists(target))
            {
                TryDelete(tmp);
            }
            return target;
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    private static void TryDelete(string path)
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
}
