using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Port of crates/studybible-store/tests/it/userdata_upgrade_restore.rs.
/// Synthetic contract fixtures, not personal userdata. Expectations: docs/SPEC.md §06.
/// </summary>
public class UserDataUpgradeRestoreTests
{
    private const string Settings = "{\"theme\":1,\"fontScale\":1.25}";
    private const string Frag = "{\"exact\":\"synthetic phrase\",\"pre\":\"before \",\"post\":\" after\"}";

    private static UserEntry Entry(string id, UserKind kind) => new()
    {
        Id = id,
        Module = "synthetic-bible",
        Kind = kind,
        Book = "GEN",
        Chapter = 1,
        Verse = 1,
        Text = "synthetic " + id,
        Context = "synthetic context",
        Created = 100,
        Updated = 200,
        Deleted = 0,
        Device = "fixture-device",
        Rev = 3,
        Vrs = "org",
        ModuleVer = "fixture-content-hash",
        CanonBook = "GEN",
        CanonCh1 = 1,
        CanonV1 = 1,
        CanonCh2 = 1,
        CanonV2 = 1,
        Frag = Frag,
    };

    private static List<UserEntry> Records()
    {
        var list = new List<UserEntry>
        {
            Entry("note", UserKind.Note),
            Entry("highlight", UserKind.Highlight),
            Entry("bookmark", UserKind.Mark),
            Entry("tag", UserKind.Tag),
            Entry("history", UserKind.History),
            Entry("deleted-note", UserKind.Note),
        };
        list[1].Text = "yellow";
        list[3].Text = "synthetic,fixture";
        list[4].Text = "hist:search";
        list[5].Deleted = 200;
        return list;
    }

    private static void WriteZip(string path, byte[] payload)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("userdata.json", CompressionLevel.NoCompression);
        using var writer = entry.Open();
        writer.Write(payload, 0, payload.Length);
    }

    private static string EntriesJson(IEnumerable<UserEntry> entries)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString("format", "studybible-userdata");
        writer.WriteString("version", "4");
        writer.WritePropertyName("entries");
        writer.WriteStartArray();
        foreach (var e in entries)
        {
            WriteEntry(writer, e);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteEntry(Utf8JsonWriter writer, UserEntry e)
    {
        writer.WriteStartObject();
        writer.WriteString("id", e.Id);
        writer.WriteString("module", e.Module);
        writer.WriteString("kind", e.Kind.AsString());
        writer.WriteString("book", e.Book);
        writer.WriteNumber("chapter", e.Chapter);
        writer.WriteNumber("verse", e.Verse);
        writer.WriteString("text", e.Text);
        writer.WriteString("context", e.Context);
        writer.WriteNumber("created", e.Created);
        writer.WriteNumber("updated", e.Updated);
        writer.WriteNumber("deleted", e.Deleted);
        writer.WriteString("device", e.Device);
        writer.WriteNumber("rev", e.Rev);
        writer.WriteString("vrs", e.Vrs);
        writer.WriteString("module_ver", e.ModuleVer);
        writer.WriteString("frag", e.Frag);
        writer.WriteString("canon_book", e.CanonBook);
        writer.WriteNumber("canon_ch1", e.CanonCh1);
        writer.WriteNumber("canon_v1", e.CanonV1);
        writer.WriteNumber("canon_ch2", e.CanonCh2);
        writer.WriteNumber("canon_v2", e.CanonV2);
        writer.WriteEndObject();
    }

    private static void Archive(string path, IEnumerable<UserEntry> entries) =>
        WriteZip(path, Encoding.UTF8.GetBytes(EntriesJson(entries)));

    private static List<UserEntry> Exported(UserData db, string path)
    {
        db.ExportZip(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Assert.Single(zip.Entries); // record zip has no metadata or attachment files
        var file = zip.GetEntry("userdata.json");
        Assert.NotNull(file);
        using var reader = new StreamReader(file!.Open(), Encoding.UTF8);
        using var doc = JsonDocument.Parse(reader.ReadToEnd());
        Assert.Equal("studybible-userdata", doc.RootElement.GetProperty("format").GetString());
        Assert.Equal("4", doc.RootElement.GetProperty("version").GetString());
        var entries = new List<UserEntry>();
        foreach (var el in doc.RootElement.GetProperty("entries").EnumerateArray())
        {
            entries.Add(new UserEntry
            {
                Id = el.GetProperty("id").GetString()!,
                Module = el.GetProperty("module").GetString()!,
                Kind = UserKindNames.TryParse(el.GetProperty("kind").GetString(), out var k) ? k : UserKind.Note,
                Book = el.GetProperty("book").GetString()!,
                Chapter = el.GetProperty("chapter").GetUInt16(),
                Verse = el.GetProperty("verse").GetUInt16(),
                Text = el.GetProperty("text").GetString()!,
                Context = el.TryGetProperty("context", out var ctx) ? ctx.GetString() ?? "" : "",
                Created = el.GetProperty("created").GetInt64(),
                Updated = el.GetProperty("updated").GetInt64(),
                Deleted = el.TryGetProperty("deleted", out var d) ? d.GetInt64() : 0,
                Device = el.TryGetProperty("device", out var dev) ? dev.GetString() ?? "" : "",
                Rev = el.TryGetProperty("rev", out var r) ? r.GetUInt32() : 0,
                Vrs = el.TryGetProperty("vrs", out var v) ? v.GetString() ?? "" : "",
                ModuleVer = el.TryGetProperty("module_ver", out var mv) ? mv.GetString() ?? "" : "",
                Frag = el.TryGetProperty("frag", out var f) ? f.GetString() ?? "" : "",
                CanonBook = el.TryGetProperty("canon_book", out var cb) ? cb.GetString() ?? "" : "",
                CanonCh1 = el.TryGetProperty("canon_ch1", out var c1) ? c1.GetUInt16() : (ushort)0,
                CanonV1 = el.TryGetProperty("canon_v1", out var v1) ? v1.GetUInt16() : (ushort)0,
                CanonCh2 = el.TryGetProperty("canon_ch2", out var c2) ? c2.GetUInt16() : (ushort)0,
                CanonV2 = el.TryGetProperty("canon_v2", out var v2) ? v2.GetUInt16() : (ushort)0,
            });
        }
        return entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
    }

    private static List<UserEntry> Sorted(List<UserEntry> entries) =>
        entries.OrderBy(e => e.Id, StringComparer.Ordinal).ToList();

    private static void Exec(SqliteConnection conn, string sql, params object?[] ps)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < ps.Length; i++)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@p" + i;
            p.Value = ps[i] ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        cmd.ExecuteNonQuery();
    }

    // Construct each documented schema independently instead of downgrading a current database.
    private static List<UserEntry> SchemaFixture(string path, int version)
    {
        ModuleReader.EnsureProvider();
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ConnectionString);
        conn.Open();
        using (conn)
        {
            Exec(conn,
                "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);" +
                "CREATE TABLE entries(" +
                "id TEXT PRIMARY KEY, module TEXT NOT NULL, kind TEXT NOT NULL," +
                "book TEXT NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL," +
                "text TEXT NOT NULL DEFAULT '', context TEXT NOT NULL DEFAULT ''," +
                "created INTEGER NOT NULL, updated INTEGER NOT NULL," +
                "deleted INTEGER NOT NULL DEFAULT 0, device TEXT NOT NULL DEFAULT ''," +
                "rev INTEGER NOT NULL DEFAULT 1);");
            if (version >= 2)
            {
                Exec(conn,
                    "ALTER TABLE entries ADD COLUMN vrs TEXT NOT NULL DEFAULT '';" +
                    "ALTER TABLE entries ADD COLUMN module_ver TEXT NOT NULL DEFAULT '';");
            }
            if (version >= 3)
            {
                Exec(conn,
                    "ALTER TABLE entries ADD COLUMN canon_book TEXT NOT NULL DEFAULT '';" +
                    "ALTER TABLE entries ADD COLUMN canon_c1 INTEGER NOT NULL DEFAULT 0;" +
                    "ALTER TABLE entries ADD COLUMN canon_v1 INTEGER NOT NULL DEFAULT 0;" +
                    "ALTER TABLE entries ADD COLUMN canon_c2 INTEGER NOT NULL DEFAULT 0;" +
                    "ALTER TABLE entries ADD COLUMN canon_v2 INTEGER NOT NULL DEFAULT 0;");
            }
            if (version >= 4)
            {
                Exec(conn, "ALTER TABLE entries ADD COLUMN frag TEXT NOT NULL DEFAULT '';");
            }
            foreach (var (key, value) in new[]
            {
                ("schema", version.ToString()),
                ("device", "fixture-device"),
                ("settings", Settings),
                ("last_position", "GEN:1"),
            })
            {
                Exec(conn, "INSERT INTO meta VALUES(@p0,@p1)", key, value);
            }
            var expected = Records();
            foreach (var e in expected)
            {
                Exec(conn,
                    "INSERT INTO entries (id,module,kind,book,chapter,verse,text,context,created,updated,deleted,device,rev)" +
                    " VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12)",
                    e.Id, e.Module, e.Kind.AsString(), e.Book, (long)e.Chapter, (long)e.Verse,
                    e.Text, e.Context, e.Created, e.Updated, e.Deleted, e.Device, (long)e.Rev);
                if (version >= 2)
                {
                    Exec(conn, "UPDATE entries SET vrs=@p1,module_ver=@p2 WHERE id=@p0", e.Id, e.Vrs, e.ModuleVer);
                }
                else
                {
                    e.Vrs = "";
                    e.ModuleVer = "";
                }
                if (version >= 3)
                {
                    Exec(conn,
                        "UPDATE entries SET canon_book=@p1,canon_c1=1,canon_v1=1,canon_c2=1,canon_v2=1 WHERE id=@p0",
                        e.Id, e.CanonBook);
                }
                // Documented backfill: schema 2 live org GEN 1:1 → org GEN 1:1.
                // Schema 1 has no vrs; schema 2 tombstones are not backfilled.
                if (version == 1 || (version == 2 && e.Deleted != 0))
                {
                    e.CanonBook = "";
                    e.CanonCh1 = 0;
                    e.CanonV1 = 0;
                    e.CanonCh2 = 0;
                    e.CanonV2 = 0;
                }
                if (version >= 4)
                {
                    Exec(conn, "UPDATE entries SET frag=@p1 WHERE id=@p0", e.Id, e.Frag);
                }
                else
                {
                    e.Frag = "";
                }
            }
            return Sorted(expected);
        }
    }

    private static void AssertSameEntries(List<UserEntry> expected, List<UserEntry> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.True(expected[i].SameAs(actual[i]),
                $"entry {expected[i].Id} differs");
        }
    }

    private static void CheckUpgrade(int version)
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "userdata.db");
            var expected = SchemaFixture(path, version);
            for (var round = 0; round < 2; round++)
            {
                var db = UserData.Open(path);
                Assert.Equal("4", db.MetaGet("schema"));
                Assert.Equal("fixture-device", db.MetaGet("device"));
                Assert.Equal(Settings, db.MetaGet("settings"));
                Assert.Equal("GEN:1", db.MetaGet("last_position"));
                AssertSameEntries(expected, Exported(db, Path.Combine(dir, "check.zip")));
                Assert.Single(db.Entries(UserKind.History));
                Assert.Single(db.Entries(UserKind.Note));
                db.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Schema_1_upgrade_and_reopen_preserve_records_and_metadata() => CheckUpgrade(1);

    [Fact]
    public void Schema_2_upgrade_and_reopen_backfill_only_live_canonical_ranges() => CheckUpgrade(2);

    [Fact]
    public void Schema_3_upgrade_and_reopen_preserve_records_and_metadata() => CheckUpgrade(3);

    [Fact]
    public void Schema_4_release_1_1_2_baseline_reopens_without_loss() => CheckUpgrade(4);

    [Fact]
    public void Corrupt_truncated_and_bad_json_archives_leave_existing_state_unchanged()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var db = UserData.Open(Path.Combine(dir, "userdata.db"));
            db.MetaSet("settings", Settings);
            var expected = Records();
            var seed = Path.Combine(dir, "seed.zip");
            Archive(seed, expected);
            db.ImportZip(seed);
            var full = File.ReadAllBytes(seed);
            var invalid = new[]
            {
                Encoding.ASCII.GetBytes("not a ZIP"),
                full.Take(full.Length / 2).ToArray(),
            };
            for (var n = 0; n < invalid.Length; n++)
            {
                var path = Path.Combine(dir, "corrupt-" + n + ".zip");
                File.WriteAllBytes(path, invalid[n]);
                var error = Assert.Throws<UserDataException>(() => db.ImportZip(path));
                Assert.NotEmpty(error.Message);
                AssertSameEntries(Sorted(expected.Select(e => e.Clone()).ToList()), Exported(db, Path.Combine(dir, "after.zip")));
                Assert.Equal(Settings, db.MetaGet("settings"));
            }
            var badJson = Path.Combine(dir, "bad-json.zip");
            WriteZip(badJson, Encoding.UTF8.GetBytes("{incomplete"));
            var ex = Assert.Throws<UserDataException>(() => db.ImportZip(badJson));
            Assert.Equal(UserDataErrorKind.BadFormat, ex.Kind);
            AssertSameEntries(Sorted(expected), Exported(db, Path.Combine(dir, "after.zip")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Invalid_later_entry_must_not_partially_apply_restore()
    {
        // P2 safe-restore acceptance gate: a failed restore neither commits earlier edits
        // nor adds earlier entries.
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "userdata.db");
            var db = UserData.Open(path);
            db.MetaSet("settings", Settings);
            var original = Entry("existing", UserKind.Note);
            var seed = Path.Combine(dir, "seed.zip");
            Archive(seed, new[] { original });
            db.ImportZip(seed);
            var changed = original.Clone();
            changed.Text = "must not commit";
            changed.Updated = 300;
            var entries = EntriesJson(new[] { changed, Entry("must-not-add", UserKind.Note) });
            // Replace the valid array tail with an invalid entry object.
            var bad = Path.Combine(dir, "invalid-entry.zip");
            var badPayload = entries.Replace(
                "]}",
                ",{\"id\":\"invalid\"}]}");
            WriteZip(bad, Encoding.UTF8.GetBytes(badPayload));
            var ex = Assert.Throws<UserDataException>(() => db.ImportZip(bad));
            Assert.Equal(UserDataErrorKind.BadFormat, ex.Kind);
            db.Dispose();
            var reopened = UserData.Open(path);
            Assert.Equal(Settings, reopened.MetaGet("settings"));
            AssertSameEntries(new List<UserEntry> { original }, Exported(reopened, Path.Combine(dir, "after.zip")));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}

/// <summary>
/// Regression tests for strict archive validation (review findings): serde defaults apply
/// only when a field is ABSENT; present-but-malformed optional fields reject the archive
/// before any write. Every archive here is a valid-CRC zip.
/// </summary>
public class UserDataStrictImportTests
{
    private static void WriteZip(string path, byte[] payload)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("userdata.json", CompressionLevel.NoCompression);
        using var writer = entry.Open();
        writer.Write(payload, 0, payload.Length);
    }

    private static string EntryJson(string id, string extraFields) =>
        "{\"id\":\"" + id + "\",\"module\":\"m\",\"kind\":\"note\",\"book\":\"GEN\"," +
        "\"chapter\":1,\"verse\":1,\"text\":\"t\",\"created\":100,\"updated\":200" + extraFields + "}";

    private static byte[] ArchiveBytes(params string[] entries)
    {
        var json = "{\"format\":\"studybible-userdata\",\"version\":\"4\",\"entries\":[" +
                   string.Join(",", entries) + "]}";
        return System.Text.Encoding.UTF8.GetBytes(json);
    }

    private static (string Dir, UserData Db) OpenTemp()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        return (dir, UserData.Open(Path.Combine(dir, "userdata.db")));
    }

    private static void Cleanup(string dir)
    {
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Malformed_tombstone_is_rejected_and_never_resurrects_a_deleted_record()
    {
        var (dir, db) = OpenTemp();
        try
        {
            var gen = StudyBible.Core.BookCode.Create("GEN");
            // Live record, then a tombstone — the state a user has after deleting a note.
            var id = db.Add(UserKind.Note, "m", gen, 1, 1, "user note", "");
            db.Remove(id);
            Assert.Empty(db.Entries(UserKind.Note));

            // A newer archive row for the same id with deleted as a STRING: pre-fix this
            // was coerced to 0 and resurrected the record because merge is newest-wins.
            var future = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 100_000;
            var malicious = "{\"id\":\"" + id + "\",\"module\":\"m\",\"kind\":\"note\",\"book\":\"GEN\"," +
                "\"chapter\":1,\"verse\":1,\"text\":\"resurrected\",\"created\":100,\"updated\":" + future +
                ",\"deleted\":\"tombstone\"}";
            var zip = Path.Combine(dir, "bad.zip");
            WriteZip(zip, ArchiveBytes(malicious));
            var ex = Assert.Throws<UserDataException>(() => db.ImportZip(zip));
            Assert.Equal(UserDataErrorKind.BadFormat, ex.Kind);

            // The tombstone is untouched: still no live note, the row itself unchanged.
            Assert.Empty(db.Entries(UserKind.Note));
            var row = db.All().Single(e => e.Id == id);
            Assert.NotEqual(0, row.Deleted);
            Assert.Equal("user note", row.Text);
        }
        finally
        {
            db.Dispose();
            Cleanup(dir);
        }
    }

    [Fact]
    public void Canon_out_of_range_and_malformed_rev_are_rejected_before_any_write()
    {
        var (dir, db) = OpenTemp();
        try
        {
            var zipRange = Path.Combine(dir, "range.zip");
            WriteZip(zipRange, ArchiveBytes(EntryJson("canon-victim", ",\"canon_ch1\":70000")));
            var ex = Assert.Throws<UserDataException>(() => db.ImportZip(zipRange));
            Assert.Equal(UserDataErrorKind.BadFormat, ex.Kind);
            Assert.Empty(db.All()); // nothing written at all

            var zipRev = Path.Combine(dir, "rev.zip");
            WriteZip(zipRev, ArchiveBytes(EntryJson("rev-victim", ",\"rev\":\"two\"")));
            Assert.Throws<UserDataException>(() => db.ImportZip(zipRev));
            Assert.Empty(db.All());

            // Wrong TYPE (string instead of number) for an optional numeric field — same rejection.
            var zipType = Path.Combine(dir, "type.zip");
            WriteZip(zipType, ArchiveBytes(EntryJson("type-victim", ",\"deleted\":\"0\"")));
            Assert.Throws<UserDataException>(() => db.ImportZip(zipType));
            Assert.Empty(db.All());

            // Non-integral number is malformed for an integer column.
            var zipFloat = Path.Combine(dir, "float.zip");
            WriteZip(zipFloat, ArchiveBytes(EntryJson("float-victim", ",\"canon_v2\":1.5")));
            Assert.Throws<UserDataException>(() => db.ImportZip(zipFloat));
            Assert.Empty(db.All());

            // Control: the same entry WITHOUT the optional fields still imports with defaults.
            var zipOk = Path.Combine(dir, "ok.zip");
            WriteZip(zipOk, ArchiveBytes(EntryJson("fine", "")));
            var stats = db.ImportZip(zipOk);
            Assert.Equal(1, stats.Added);
            var e = db.All().Single();
            Assert.Equal(0, e.Deleted);
            Assert.Equal((ushort)0, e.CanonCh1);
        }
        finally
        {
            db.Dispose();
            Cleanup(dir);
        }
    }

    [Fact]
    public void Invalid_utf8_inside_note_text_rejects_the_archive()
    {
        var (dir, db) = OpenTemp();
        try
        {
            // Structurally valid JSON and valid-CRC zip; the note text contains raw byte 0xff,
            // which is not valid UTF-8. Rust read_to_string rejects the whole archive here.
            var head = System.Text.Encoding.UTF8.GetBytes(
                "{\"format\":\"studybible-userdata\",\"version\":\"4\",\"entries\":[" +
                "{\"id\":\"utf8-victim\",\"module\":\"m\",\"kind\":\"note\",\"book\":\"GEN\"," +
                "\"chapter\":1,\"verse\":1,\"text\":\"bad");
            var tail = System.Text.Encoding.UTF8.GetBytes(
                "byte\",\"created\":100,\"updated\":200}]}");
            var payload = new byte[head.Length + 1 + tail.Length];
            head.CopyTo(payload, 0);
            payload[head.Length] = 0xff;
            tail.CopyTo(payload, head.Length + 1);
            var zip = Path.Combine(dir, "utf8.zip");
            WriteZip(zip, payload);
            Assert.Throws<UserDataException>(() => db.ImportZip(zip));
            Assert.Empty(db.All());
        }
        finally
        {
            db.Dispose();
            Cleanup(dir);
        }
    }

    [Fact]
    public void Valid_archive_with_all_optional_fields_still_roundtrips()
    {
        var (dir, db) = OpenTemp();
        try
        {
            var zip = Path.Combine(dir, "good.zip");
            WriteZip(zip, ArchiveBytes(EntryJson("good",
                ",\"context\":\"c\",\"deleted\":0,\"device\":\"d\",\"rev\":3,\"vrs\":\"org\"," +
                "\"module_ver\":\"h\",\"frag\":\"{}\",\"canon_book\":\"GEN\",\"canon_ch1\":1,\"canon_v1\":1,\"canon_ch2\":1,\"canon_v2\":1")));
            var stats = db.ImportZip(zip);
            Assert.Equal(1, stats.Added);
            var e = db.All().Single();
            Assert.Equal(3u, e.Rev);
            Assert.Equal((ushort)1, e.CanonCh1);
            Assert.Equal("c", e.Context);
        }
        finally
        {
            db.Dispose();
            Cleanup(dir);
        }
    }
}
