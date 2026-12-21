using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Real Flutter userdata.db oracle comparison. The production database is never opened in
/// place: the test copies it (plus WAL companions) into a temp directory, opens the copy,
/// exports and compares every row against the export the Rust oracle
/// (crates/studybible-store UserData) produced from an independent copy of the same file.
/// External user data is never committed: without the fixture the test no-ops, and so it
/// no-ops without the oracle zip (the recipe is in docs/BUILD.md, "userdata oracle");
/// %STUDYBIBLE_RUST_ORACLE_REQUIRED%=1 turns a missing oracle into a failure.
/// Fixture: %STUDYBIBLE_FLUTTER_USERDATA% or /home/ged300/StudyBible-data/userdata.db.
/// Oracle zip: %STUDYBIBLE_RUST_ORACLE_ZIP% or .empryo/tmp/userdata-work/rust-export.zip,
/// generated from a copy of the same fixture with `cargo run -p ud-oracle -- <copy> <zip>`.
/// </summary>
public class UserDataFlutterOracleTests
{
    private static string? FixturePath()
    {
        var env = Environment.GetEnvironmentVariable("STUDYBIBLE_FLUTTER_USERDATA");
        if (!string.IsNullOrEmpty(env) && File.Exists(env))
        {
            return env;
        }
        const string fallback = "/home/ged300/StudyBible-data/userdata.db";
        return File.Exists(fallback) ? fallback : null;
    }

    private static string? OracleZipPath()
    {
        var env = Environment.GetEnvironmentVariable("STUDYBIBLE_RUST_ORACLE_ZIP");
        if (!string.IsNullOrEmpty(env) && File.Exists(env))
        {
            return env;
        }
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, ".empryo", "tmp", "userdata-work", "rust-export.zip");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            if (File.Exists(Path.Combine(dir.FullName, "Cargo.toml")))
            {
                return null;
            }
            dir = dir.Parent;
        }
        return null;
    }

    private static bool OracleRequired()
    {
        var env = Environment.GetEnvironmentVariable("STUDYBIBLE_RUST_ORACLE_REQUIRED");
        return env is "1" or "true";
    }

    private static Dictionary<string, SortedDictionary<string, JsonElement>> ReadZipEntries(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var file = zip.GetEntry("userdata.json");
        Assert.NotNull(file);
        using var reader = new StreamReader(file!.Open());
        using var doc = JsonDocument.Parse(reader.ReadToEnd());
        Assert.Equal("studybible-userdata", doc.RootElement.GetProperty("format").GetString());
        var map = new Dictionary<string, SortedDictionary<string, JsonElement>>();
        foreach (var el in doc.RootElement.GetProperty("entries").EnumerateArray())
        {
            var row = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var prop in el.EnumerateObject())
            {
                row[prop.Name] = prop.Value.Clone();
            }
            map[row["id"].GetString()!] = row;
        }
        return map;
    }

    [Fact]
    public void Flutter_copy_export_matches_rust_oracle_row_for_row()
    {
        var fixture = FixturePath();
        if (fixture is null)
        {
            // External user data is never committed; without a local copy there is nothing to compare.
            return;
        }
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-oracle-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            // Never touch the original: copy the database and its WAL companions.
            var copy = Path.Combine(dir, "userdata-copy.db");
            File.Copy(fixture, copy);
            foreach (var suffix in new[] { "-wal", "-shm" })
            {
                if (File.Exists(fixture + suffix))
                {
                    File.Copy(fixture + suffix, copy + suffix);
                }
            }

            // Raw baseline of the copy before UserData ever opens it.
            ModuleReader.EnsureProvider();
            long rawCount;
            using (var probe = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy }.ConnectionString))
            {
                probe.Open();
                using var cmd = probe.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM entries";
                rawCount = (long)cmd.ExecuteScalar()!;
            }

            using var db = UserData.Open(copy);
            Assert.Equal("4", db.MetaGet("schema"));
            var zipPath = Path.Combine(dir, "dotnet-export.zip");
            var exported = db.ExportZip(zipPath);
            Assert.Equal((int)rawCount, exported); // nothing lost, nothing invented

            var oracle = OracleZipPath();
            if (oracle is null)
            {
                // The oracle zip carries real user data, so it is not committed either: a clone
                // without it has nothing to compare against. Recipe (docs/BUILD.md):
                // cargo run -p ud-oracle -- <copy of userdata.db> .empryo/tmp/userdata-work/rust-export.zip
                Assert.False(OracleRequired(),
                    "rust oracle zip missing (STUDYBIBLE_RUST_ORACLE_REQUIRED=1) — generate it with " +
                    "\"cargo run -p ud-oracle -- <copy of userdata.db> .empryo/tmp/userdata-work/rust-export.zip\"");
                return;
            }
            var oracleEntries = ReadZipEntries(oracle);
            var dotnetEntries = ReadZipEntries(zipPath);
            Assert.Equal(oracleEntries.Count, dotnetEntries.Count);
            var fields = new[]
            {
                "book", "canon_book", "canon_ch1", "canon_ch2", "canon_v1", "canon_v2",
                "chapter", "context", "created", "deleted", "device", "frag", "id", "kind",
                "module", "module_ver", "rev", "text", "updated", "verse", "vrs",
            };
            foreach (var (id, oracleRow) in oracleEntries)
            {
                Assert.True(dotnetEntries.TryGetValue(id, out var dotnetRow), "missing entry " + id);
                foreach (var field in fields)
                {
                    var o = oracleRow[field];
                    var d = dotnetRow![field];
                    Assert.True(JsonElement.DeepEquals(o, d),
                        $"entry {id} field {field}: oracle={o} dotnet={d}");
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
