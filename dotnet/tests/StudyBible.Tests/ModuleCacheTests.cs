using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using StudyBible.Data;
using Xunit;
using ZstdSharp;

namespace StudyBible.Tests;

public class ModuleCacheTests
{
    [Theory]
    [InlineData("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1")]
    [InlineData("abcdefghbcdefghicdefghijdefghijkefghijklfghijklmghijklmnhijklmnoijklmnopjklmnopqklmnopqrlmnopqrsmnopqrstnopqrstu", "cf5b16a778af8380036ce59e7b0492370b249b11e8f07a51afac45037afee9d1")]
    public void Sha256_matches_fips_vectors(string input, string expectedHex)
    {
        var hasher = new Sha256Managed();
        hasher.Update(Encoding.ASCII.GetBytes(input));
        Assert.Equal(expectedHex, Hex(hasher.FinalizeDigest()));
    }

    [Fact]
    public void Sha256_matches_million_a_fips_vector()
    {
        var hasher = new Sha256Managed();
        var chunk = Encoding.ASCII.GetBytes(new string('a', 8192));
        var left = 1_000_000;
        while (left > 0)
        {
            var take = Math.Min(left, chunk.Length);
            hasher.Update(chunk.AsSpan(0, take));
            left -= take;
        }
        Assert.Equal("cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0", Hex(hasher.FinalizeDigest()));
    }

    [Fact]
    public void Sha256_odd_sized_chunks_match_one_block()
    {
        var input = new byte[10_000];
        for (var i = 0; i < input.Length; i++)
        {
            input[i] = (byte)(i * 31 + 17);
        }
        var one = new Sha256Managed();
        one.Update(input);
        var odd = new Sha256Managed();
        var offset = 0;
        var sizes = new[] { 1, 63, 2, 65, 3, 127, 5, 64, 7, 255, 11, 511 };
        for (var n = 0; offset < input.Length; n++)
        {
            var take = Math.Min(sizes[n % sizes.Length], input.Length - offset);
            odd.Update(input.AsSpan(offset, take));
            offset += take;
        }
        Assert.Equal(Hex(one.FinalizeDigest()), Hex(odd.FinalizeDigest()));
    }

    [Fact]
    public void Sha256_stream_hash_matches_framework_and_leaves_stream_open()
    {
        var input = Encoding.UTF8.GetBytes("streamed sha input — потоковый вход");
        using var stream = new MemoryStream(input);
        var managed = Sha256Managed.ComputeHash(stream);
        Assert.Equal(Hex(System.Security.Cryptography.SHA256.HashData(input)), Hex(managed));
        Assert.True(stream.CanRead);
        Assert.Equal(input.Length, stream.Position);
    }

    [Fact]
    public void Cache_constants_match_the_rust_budget_and_stale_tmp_age()
    {
        Assert.Equal(400L << 20, ModuleCache.DefaultBudgetBytes);
        Assert.Equal(3600, ModuleCache.StaleTmpSeconds);
    }

    [Fact]
    public void Cached_path_is_stem_plus_first_32_lowercase_hex_sha256_chars()
    {
        using var scratch = Scratch();
        var source = CreateZstdSbz(scratch.Path, "tiny");
        using var input = File.OpenRead(source);
        var reference = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input), 0, 16).ToLowerInvariant();
        var cached = ModuleCache.CachedPath(source, Path.Combine(scratch.Path, "cache"));
        Assert.Equal("tiny-" + reference + ".sb", Path.GetFileName(cached));
        Assert.Equal(Path.Combine(scratch.Path, "cache"), Path.GetDirectoryName(cached));
    }

    [Fact]
    public void Real_russyn_sbz_cache_name_is_pinned()
    {
        var source = Path.Combine(RepoRoot(), "apps", "studybible-flutter", "assets", "modules", "russyn.sbz");
        var cached = ModuleCache.CachedPath(source, "cache");
        Assert.Equal("russyn-77d9be76e7a63ac190962c7864252205.sb", Path.GetFileName(cached));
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

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();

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
