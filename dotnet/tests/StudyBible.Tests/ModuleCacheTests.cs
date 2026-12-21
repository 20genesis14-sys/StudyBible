using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;
using ZstdSharp;

namespace StudyBible.Tests;

public class ModuleCacheTests
{
    [Fact]
    public void Cache_constants_match_the_rust_budget_and_stale_tmp_age()
    {
        Assert.Equal(400L << 20, ModuleCache.DefaultBudgetBytes);
        Assert.Equal(3600, ModuleCache.StaleTmpSeconds);
    }

    [Fact]
    public void Cached_path_is_stem_plus_first_32_lowercase_hex_blake3_chars()
    {
        using var scratch = Scratch();
        var source = CreateZstdSbz(scratch.Path, "tiny");
        var reference = Convert.ToHexString(Blake3Hasher.Hash(File.ReadAllBytes(source)), 0, 16).ToLowerInvariant();
        var cached = ModuleCache.CachedPath(source, Path.Combine(scratch.Path, "cache"));
        Assert.Equal("tiny-" + reference + ".sb", Path.GetFileName(cached));
        Assert.Equal(Path.Combine(scratch.Path, "cache"), Path.GetDirectoryName(cached));
    }

    [Fact]
    public void Cached_path_streams_a_multi_block_source_to_the_same_key()
    {
        using var scratch = Scratch();
        var source = Path.Combine(scratch.Path, "big.sbz");
        var bytes = new byte[(64 * 1024 * 3) + 1234];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(i * 37 + 11);
        }
        File.WriteAllBytes(source, bytes);
        var expected = Convert.ToHexString(Blake3Hasher.Hash(bytes), 0, 16).ToLowerInvariant();
        Assert.Equal("big-" + expected + ".sb", Path.GetFileName(ModuleCache.CachedPath(source, Path.Combine(scratch.Path, "cache"))));
    }

    [Fact]
    public void Real_russyn_sbz_cache_name_is_pinned()
    {
        var source = Path.Combine(RepoRoot(), "apps", "studybible-flutter", "assets", "modules", "russyn.sbz");
        var cached = ModuleCache.CachedPath(source, "cache");
        Assert.Equal("russyn-ef630e439dca1130f71c3b201465dbf9.sb", Path.GetFileName(cached));
    }

    [Fact]
    public void Evict_removes_oldest_entries_until_the_budget_is_met()
    {
        using var scratch = Scratch();
        var old = WriteSizedFile(scratch.Path, "old.sb", 500, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var middle = WriteSizedFile(scratch.Path, "middle.sb", 400, new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var fresh = WriteSizedFile(scratch.Path, "fresh.sb", 300, new DateTime(2024, 1, 3, 0, 0, 0, DateTimeKind.Utc));
        var left = ModuleCache.Evict(scratch.Path, 700);
        Assert.Equal(700, left);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(middle));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Evict_never_removes_a_keep_entry_even_over_budget()
    {
        using var scratch = Scratch();
        var pinned = WriteSizedFile(scratch.Path, "pinned.sb", 800, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var middle = WriteSizedFile(scratch.Path, "middle.sb", 400, new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var fresh = WriteSizedFile(scratch.Path, "fresh.sb", 300, new DateTime(2024, 1, 3, 0, 0, 0, DateTimeKind.Utc));
        var keep = new HashSet<string>(StringComparer.Ordinal) { pinned };
        var left = ModuleCache.Evict(scratch.Path, 700, keep);
        Assert.Equal(800, left);
        Assert.True(File.Exists(pinned));
        Assert.False(File.Exists(middle));
        Assert.False(File.Exists(fresh));
    }

    [Fact]
    public void Evict_deletes_only_stale_tmp_files()
    {
        using var scratch = Scratch();
        var stale = WriteSizedFile(scratch.Path, "stale.sb.tmp.123.abc", 100, DateTime.UtcNow.AddSeconds(-ModuleCache.StaleTmpSeconds - 1));
        var fresh = WriteSizedFile(scratch.Path, "fresh.sb.tmp.123.def", 100, DateTime.UtcNow.AddSeconds(-10));
        var left = ModuleCache.Evict(scratch.Path, 0);
        Assert.Equal(0, left);
        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Evict_missing_directory_returns_zero()
    {
        using var scratch = Scratch();
        Assert.Equal(0, ModuleCache.Evict(Path.Combine(scratch.Path, "missing"), 1));
    }

    [Fact]
    public void Touch_sets_modification_time_close_to_now()
    {
        using var scratch = Scratch();
        var path = WriteSizedFile(scratch.Path, "entry.sb", 1, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var before = DateTime.UtcNow;
        ModuleCache.Touch(path);
        var after = DateTime.UtcNow;
        var touched = File.GetLastWriteTimeUtc(path);
        Assert.True(touched >= before.AddSeconds(-2), touched.ToString("O"));
        Assert.True(touched <= after.AddSeconds(2), touched.ToString("O"));
    }

    [Fact]
    public void Non_writable_cache_directory_fails_as_clean_io_error()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return;
        }
        using var scratch = Scratch();
        var source = CreateZstdSbz(scratch.Path, "nonwritable-source");
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        const UnixFileMode readOnlyMode = UnixFileMode.UserRead | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        const UnixFileMode writableMode = readOnlyMode | UnixFileMode.UserWrite;
        File.SetUnixFileMode(cache, readOnlyMode);
        try
        {
            var error = Assert.Throws<ModuleException>(() => ModuleReader.Open(source, cache));
            Assert.Equal(ModuleErrorKind.Io, error.Kind);
            Assert.Equal("I/O: module cache directory is not writable: " + cache, error.Message);
            Assert.NotNull(error.InnerException);
        }
        finally
        {
            File.SetUnixFileMode(cache, writableMode);
        }
    }

    [Fact]
    public void Unknown_codec_is_bad_format_and_leaves_no_cache_fragment()
    {
        using var scratch = Scratch();
        var source = WriteSbzBytes(scratch.Path, "unknown.sbz", 9, Array.Empty<byte>());
        AssertBadFormatAndCacheClean(source, scratch.Path);
    }

    [Fact]
    public void Truncated_zstd_sbz_is_bad_format_and_leaves_no_cache_fragment()
    {
        using var scratch = Scratch();
        var valid = CreateZstdSbz(scratch.Path, "valid-zstd");
        var bytes = File.ReadAllBytes(valid);
        var source = Path.Combine(scratch.Path, "truncated-zstd.sbz");
        File.WriteAllBytes(source, bytes[..(bytes.Length * 3 / 4)]);
        AssertBadFormatAndCacheClean(source, scratch.Path);
    }

    [Fact]
    public void Garbage_zstd_frame_is_bad_format_and_leaves_no_cache_fragment()
    {
        using var scratch = Scratch();
        var source = WriteSbzBytes(scratch.Path, "garbage-zstd.sbz", 0, Encoding.ASCII.GetBytes("this is deliberately not a zstd frame"));
        AssertBadFormatAndCacheClean(source, scratch.Path);
    }

    [Fact]
    public void Truncated_brotli_sbz_is_bad_format_and_leaves_no_cache_fragment()
    {
        using var scratch = Scratch();
        var valid = CreateBrotliSbz(scratch.Path, "valid-brotli");
        var bytes = File.ReadAllBytes(valid);
        var source = Path.Combine(scratch.Path, "truncated-brotli.sbz");
        File.WriteAllBytes(source, bytes[..Math.Max(5, bytes.Length * 3 / 4)]);
        AssertBadFormatAndCacheClean(source, scratch.Path);
    }

    [Fact]
    public void Empty_zstd_payload_is_bad_format_and_leaves_no_cache_fragment()
    {
        using var scratch = Scratch();
        var source = WriteSbzBytes(scratch.Path, "empty-zstd.sbz", 0, Array.Empty<byte>());
        AssertBadFormatAndCacheClean(source, scratch.Path);
    }

    [Fact]
    public void Ensure_unpacked_reuses_the_same_entry_without_rewriting_it()
    {
        using var scratch = Scratch();
        var source = CreateZstdSbz(scratch.Path, "reused");
        var cache = Path.Combine(scratch.Path, "cache");
        var first = ModuleCache.EnsureUnpacked(source, cache);
        using (var output = new FileStream(first, FileMode.Append, FileAccess.Write, FileShare.None))
        {
            output.WriteByte(0x5a);
        }
        var firstBytes = File.ReadAllBytes(first);
        var oldTime = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(first, oldTime);
        var second = ModuleCache.EnsureUnpacked(source, cache);
        Assert.Equal(first, second);
        Assert.Equal(firstBytes, File.ReadAllBytes(second));
        Assert.True(File.GetLastWriteTimeUtc(second) > oldTime);
    }

    [Fact]
    public void Open_trims_the_cache_directory_to_the_budget_it_is_given()
    {
        using var scratch = Scratch();
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        var source = CreateZstdSbzFromModule(scratch.Path, "budgeted-open");
        var other = WriteSizedFile(cache, "other-0123456789abcdef.sb", 4096, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        // A budget of one byte fits nothing but the entry the open pins.
        using var module = ModuleReader.Open(source, cache, 1L);
        Assert.Equal("oracle-test", module.Meta.Id);
        Assert.False(File.Exists(other));
        Assert.True(File.Exists(ModuleCache.CachedPath(source, cache)));
    }

    [Fact]
    public void Ensure_unpacked_applies_an_explicit_budget()
    {
        using var scratch = Scratch();
        var cache = Path.Combine(scratch.Path, "cache");
        Directory.CreateDirectory(cache);
        var source = CreateZstdSbzFromModule(scratch.Path, "budgeted-unpack");
        var other = WriteSizedFile(cache, "other-0123456789abcdef.sb", 4096, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var cached = ModuleCache.EnsureUnpacked(source, cache, 1L);
        Assert.True(File.Exists(cached));
        Assert.False(File.Exists(other));
    }

    private static void AssertBadFormatAndCacheClean(string source, string scratch)
    {
        var cache = Path.Combine(scratch, "cache");
        var target = ModuleCache.CachedPath(source, cache);
        var error = Assert.Throws<ModuleException>(() => ModuleReader.Open(source, cache));
        Assert.Equal(ModuleErrorKind.BadFormat, error.Kind);
        Assert.False(File.Exists(target));
        if (Directory.Exists(cache))
        {
            Assert.DoesNotContain(Directory.EnumerateFiles(cache), path => Path.GetFileName(path).Contains(".tmp.", StringComparison.Ordinal));
        }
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

    private static string CreateZstdSbzFromModule(string dir, string stem)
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

    private static string CreateBrotliSbz(string dir, string stem)
    {
        var image = CreateSqliteImage(Path.Combine(dir, stem + ".seed.sb"));
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            brotli.Write(image, 0, image.Length);
        }
        return WriteSbzBytes(dir, stem + ".sbz", 1, output.ToArray());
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

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "apps", "studybible-flutter", "assets", "modules", "russyn.sbz")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root with russyn.sbz not found above " + AppContext.BaseDirectory);
    }

    private static string WriteSizedFile(string dir, string name, int size, DateTime modifiedUtc)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, new byte[size]);
        File.SetLastWriteTimeUtc(path, modifiedUtc);
        return path;
    }


    private static TempDirectory Scratch() => new();

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sbcache-test-" + Guid.NewGuid().ToString("N"));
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
