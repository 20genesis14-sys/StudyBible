using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Buffers;
using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.Data.Sqlite;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>
/// User database: notes, bookmarks, highlights, tags, history (oracle:
/// crates/studybible-store/src/userdata.rs, ADR 0008). A separate SQLite file with a
/// schema version in meta. Deletion is a tombstone so that archive merge lets a
/// deletion beat an older record; merge is newest-updated-wins. Backup is a zip
/// with a single userdata.json.
/// Schema 2: + vrs, module_ver (relink base). Schema 3: + canon_* (org range).
/// Schema 4: + frag (verse fragment selector {exact,pre,post} as JSON).
/// </summary>
public sealed class UserData : IDisposable
{
    public const string SchemaVersion = "4";

    // SqliteConnection is not thread-safe and the shell touches userdata both on the UI
    // thread and from the search debounce timer thread (Stage 4 M2): every instance method
    // below is [MethodImpl(Synchronized)], so they all serialize on this instance's monitor.
    // Composite callers (AppServices.PushHistory) lock on the UserData instance itself to
    // make a read-modify-write sequence atomic against the same monitor.
    private readonly SqliteConnection _connection;
    /// <summary>Unique id of this database (device); lives in meta.</summary>
    private readonly string _device;

    private static int _sequence;

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Record id: 13 hex digits of unix milliseconds + 5 hex digits of a process sequence.</summary>
    internal static string NewId()
    {
        var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var seq = Interlocked.Increment(ref _sequence) - 1;
        return ms.ToString("x013") + (seq & 0xfffff).ToString("x05");
    }

    private UserData(SqliteConnection connection, string device)
    {
        _connection = connection;
        _device = device;
    }

    /// <summary>Canonical org range of verse <paramref name="key"/> in versification <paramref name="vrs"/>:
    /// the extreme points of the ToOrg list; null when the verse is not in org.</summary>
    public static (VerseKey From, VerseKey To)? CanonRange(Versification vrs, VerseKey key)
    {
        var org = vrs.ToOrg(key);
        if (org.Count == 0)
        {
            return null;
        }
        return (org.Min(), org.Max());
    }

    public static UserData Open(string path)
    {
        ModuleReader.EnsureProvider();
        try
        {
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWriteCreate,
            };
            var connection = new SqliteConnection(builder.ConnectionString);
            connection.Open();
            // Another connection (backup tool, second process) may hold the write lock
            // briefly; wait instead of failing the open.
            Execute(connection, "PRAGMA busy_timeout=5000");
            Execute(connection, "PRAGMA journal_mode=WAL");
            using var migration = connection.BeginTransaction();
            Execute(connection,
                "CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);" +
                "CREATE TABLE IF NOT EXISTS entries(" +
                "id TEXT PRIMARY KEY," +
                "module TEXT NOT NULL," +
                "kind TEXT NOT NULL," +
                "book TEXT NOT NULL," +
                "chapter INTEGER NOT NULL," +
                "verse INTEGER NOT NULL," +
                "text TEXT NOT NULL DEFAULT ''," +
                "context TEXT NOT NULL DEFAULT ''," +
                "created INTEGER NOT NULL," +
                "updated INTEGER NOT NULL," +
                "deleted INTEGER NOT NULL DEFAULT 0," +
                "device TEXT NOT NULL DEFAULT ''," +
                "rev INTEGER NOT NULL DEFAULT 1," +
                "vrs TEXT NOT NULL DEFAULT ''," +
                "module_ver TEXT NOT NULL DEFAULT ''," +
                "canon_book TEXT NOT NULL DEFAULT ''," +
                "canon_c1 INTEGER NOT NULL DEFAULT 0," +
                "canon_v1 INTEGER NOT NULL DEFAULT 0," +
                "canon_c2 INTEGER NOT NULL DEFAULT 0," +
                "canon_v2 INTEGER NOT NULL DEFAULT 0," +
                "frag TEXT NOT NULL DEFAULT '');" +
                "CREATE INDEX IF NOT EXISTS entries_anchor ON entries(module, book, chapter, verse);");
            var version = ScalarString(connection, "SELECT value FROM meta WHERE key='schema'");
            switch (version)
            {
                case null:
                    Execute(connection, "INSERT INTO meta VALUES('schema', @p0)", SchemaVersion);
                    break;
                case SchemaVersion:
                case "3":
                    break;
                // Migration 1→3 / 2→3: relink and canon columns are added empty, then canon
                // is backfilled from the recorded vrs of every live record.
                case "1":
                    Execute(connection,
                        "ALTER TABLE entries ADD COLUMN vrs TEXT NOT NULL DEFAULT '';" +
                        "ALTER TABLE entries ADD COLUMN module_ver TEXT NOT NULL DEFAULT '';" +
                        "ALTER TABLE entries ADD COLUMN canon_book TEXT NOT NULL DEFAULT '';" +
                        "ALTER TABLE entries ADD COLUMN canon_c1 INTEGER NOT NULL DEFAULT 0;" +
                        "ALTER TABLE entries ADD COLUMN canon_v1 INTEGER NOT NULL DEFAULT 0;" +
                        "ALTER TABLE entries ADD COLUMN canon_c2 INTEGER NOT NULL DEFAULT 0;" +
                        "ALTER TABLE entries ADD COLUMN canon_v2 INTEGER NOT NULL DEFAULT 0;" +
                        "UPDATE meta SET value='3' WHERE key='schema';");
                    BackfillCanon(connection);
                    break;
                case "2":
                    Execute(connection,
                        "ALTER TABLE entries ADD COLUMN canon_book TEXT NOT NULL DEFAULT '';" +
                        "ALTER TABLE entries ADD COLUMN canon_c1 INTEGER NOT NULL DEFAULT 0;" +
                        "ALTER TABLE entries ADD COLUMN canon_v1 INTEGER NOT NULL DEFAULT 0;" +
                        "ALTER TABLE entries ADD COLUMN canon_c2 INTEGER NOT NULL DEFAULT 0;" +
                        "ALTER TABLE entries ADD COLUMN canon_v2 INTEGER NOT NULL DEFAULT 0;" +
                        "UPDATE meta SET value='3' WHERE key='schema';");
                    BackfillCanon(connection);
                    break;
                default:
                    throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: схема " + version);
            }
            // Migration 3→4: verse-fragment text selector.
            if (ScalarString(connection, "SELECT value FROM meta WHERE key='schema'") == "3")
            {
                Execute(connection,
                    "ALTER TABLE entries ADD COLUMN frag TEXT NOT NULL DEFAULT '';" +
                    "UPDATE meta SET value='4' WHERE key='schema';");
            }
            var device = ScalarString(connection, "SELECT value FROM meta WHERE key='device'");
            if (device is null)
            {
                device = NewId();
                Execute(connection, "INSERT INTO meta VALUES('device', @p0)", device);
            }
            // Legacy service-record automigration (14.10.2026, group 1):
            // 1) old history records kind='mark' with text LIKE 'hist%' → kind='hist';
            // 2) settings from entries(module='settings', book='SET') → meta('settings');
            // 3) last position from entries(module='*', text='pos') → meta('last_position').
            Execute(connection, "UPDATE entries SET kind='hist' WHERE kind='mark' AND text LIKE 'hist%'");
            var legacySettings = ScalarString(connection,
                "SELECT context FROM entries WHERE kind='mark' AND module='settings' AND book='SET' AND deleted=0 ORDER BY updated DESC LIMIT 1");
            if (legacySettings is not null)
            {
                var hasMeta = ScalarString(connection, "SELECT value FROM meta WHERE key='settings'");
                if (hasMeta is null && legacySettings.Length > 0)
                {
                    Execute(connection, "INSERT OR REPLACE INTO meta VALUES('settings', @p0)", legacySettings);
                }
                Execute(connection,
                    "UPDATE entries SET deleted=@p0 WHERE kind='mark' AND module='settings' AND book='SET' AND deleted=0",
                    Now());
            }
            var legacyPos = ScalarPair(connection,
                "SELECT book, chapter FROM entries WHERE kind='mark' AND module='*' AND text='pos' AND deleted=0 ORDER BY updated DESC LIMIT 1");
            if (legacyPos is not null)
            {
                var hasPos = ScalarString(connection, "SELECT value FROM meta WHERE key='last_position'");
                if (hasPos is null)
                {
                    Execute(connection, "INSERT OR REPLACE INTO meta VALUES('last_position', @p0)",
                        legacyPos.Value.Book + ":" + legacyPos.Value.Chapter);
                }
                Execute(connection,
                    "UPDATE entries SET deleted=@p0 WHERE kind='mark' AND module='*' AND text='pos' AND deleted=0",
                    Now());
            }
            migration.Commit();
            return new UserData(connection, device);
        }
        catch (UserDataException)
        {
            throw;
        }
        catch (SqliteException e)
        {
            throw new UserDataException(UserDataErrorKind.Sqlite, "SQLite: " + e.Message, e);
        }
        catch (IOException e)
        {
            throw new UserDataException(UserDataErrorKind.Io, "ввод-вывод: " + e.Message, e);
        }
    }

    [MethodImpl(MethodImplOptions.Synchronized)]
    public void Dispose() => _connection.Dispose();

    /// <summary>Read a value from the meta table (settings, last_position and others).</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public string? MetaGet(string key) =>
        ScalarString(_connection, "SELECT value FROM meta WHERE key=@p0", key);

    /// <summary>Write a value to the meta table.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public void MetaSet(string key, string value) =>
        Execute(_connection, "INSERT OR REPLACE INTO meta VALUES(@p0, @p1)", key, value);

    /// <summary>Remove a key from the meta table.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public void MetaRemove(string key) =>
        Execute(_connection, "DELETE FROM meta WHERE key=@p0", key);

    /// <summary>Add a record; returns its id. No module provenance is written — see <see cref="AddEx"/>.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public string Add(UserKind kind, string module, BookCode book, ushort chapter, ushort verse, string text, string context) =>
        AddEx(kind, module, book, chapter, verse, text, context, new UserBind());

    /// <summary><see cref="Add"/> + module metadata: versification, module identity and the org canon range.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public string AddEx(UserKind kind, string module, BookCode book, ushort chapter, ushort verse,
        string text, string context, UserBind bind) =>
        AddFrag(kind, module, book, chapter, verse, text, context, "", bind, null);

    /// <summary>
    /// <see cref="AddEx"/> + verse-fragment selector and batch timestamp:
    /// frag is {exact,pre,post} as JSON (empty = whole verse); created is the shared time
    /// of one action's record group (multi-verse highlight), null = now.
    /// </summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public string AddFrag(UserKind kind, string module, BookCode book, ushort chapter, ushort verse,
        string text, string context, string frag, UserBind bind, long? created)
    {
        var id = NewId();
        var t = created ?? Now();
        string cb = "";
        ushort c1 = 0, v1 = 0, c2 = 0, v2 = 0;
        if (bind.CanonFrom is { } f && bind.CanonTo is { } to)
        {
            cb = f.Book.AsString();
            c1 = f.Chapter;
            v1 = f.Verse;
            c2 = to.Chapter;
            v2 = to.Verse;
        }
        Execute(_connection,
            "INSERT INTO entries VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,0,@p10,1,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18)",
            id, module, kind.AsString(), book.AsString(), (long)chapter, (long)verse,
            text, context, t, t, _device, bind.Vrs, bind.ModuleVer,
            cb, (long)c1, (long)v1, (long)c2, (long)v2, frag);
        return id;
    }

    private const string EntryColumns =
        "id, module, kind, book, chapter, verse, text, context, created, updated, deleted, device, rev, vrs, module_ver, canon_book, canon_c1, canon_v1, canon_c2, canon_v2, frag";

    /// <summary>
    /// Live records of a kind; module filters by module. With module null the service
    /// pseudo-modules (*, settings) are excluded.
    /// </summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public List<UserEntry> Entries(UserKind kind, string? module = null)
    {
        var sql = "SELECT " + EntryColumns + " FROM entries WHERE kind=@p0 AND deleted=0";
        var list = new List<UserEntry>();
        if (module is not null)
        {
            sql += " AND module=@p1 ORDER BY book, chapter, verse";
            using var cmd = Command(sql, kind.AsString(), module);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(RowToEntry(reader));
        }
        else
        {
            sql += " AND module != '*' AND module != 'settings' ORDER BY module, book, chapter, verse";
            using var cmd = Command(sql, kind.AsString());
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) list.Add(RowToEntry(reader));
        }
        return list;
    }

    /// <summary>All live user records (hl, note, mark, tag) of one chapter.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public List<UserEntry> EntriesForChapter(string module, BookCode book, ushort chapter)
    {
        var list = new List<UserEntry>();
        using var cmd = Command(
            "SELECT " + EntryColumns + " FROM entries WHERE module=@p0 AND book=@p1 AND chapter=@p2" +
            " AND deleted=0 AND kind IN ('hl','note','mark','tag') ORDER BY verse, created",
            module, book.AsString(), (long)chapter);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(RowToEntry(reader));
        return list;
    }

    /// <summary>Tombstone: the record is marked deleted and stays in the database for merging.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public bool Remove(string id)
    {
        var t = Now();
        using var cmd = Command(
            "UPDATE entries SET deleted=@p0, updated=@p0, rev=rev+1, device=@p1 WHERE id=@p2",
            t, _device, id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>Update the record text (note, caption, colour) — updated becomes current.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public bool Update(string id, string text)
    {
        using var cmd = Command(
            "UPDATE entries SET text=@p0, updated=@p1, rev=rev+1, device=@p2 WHERE id=@p3 AND deleted=0",
            text, Now(), _device, id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>All records including tombstones — for export and merge.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public List<UserEntry> All()
    {
        var list = new List<UserEntry>();
        using var cmd = Command("SELECT " + EntryColumns + " FROM entries");
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(RowToEntry(reader));
        return list;
    }

    /// <summary>Export to zip: one file userdata.json (stored uncompressed — the files are small anyway).</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public int ExportZip(string path)
    {
        var entries = All();
        var json = ExportJson(entries);
        try
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            var entry = zip.CreateEntry("userdata.json", CompressionLevel.NoCompression);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(json);
        }
        catch (IOException e)
        {
            throw new UserDataException(UserDataErrorKind.Io, "ввод-вывод: " + e.Message, e);
        }
        return entries.Count;
    }

    /// <summary>Serialize the export document (format/version/entries) in the serde_json layout.</summary>
    internal static string ExportJson(List<UserEntry> entries)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", "studybible-userdata");
            writer.WriteString("version", SchemaVersion);
            writer.WritePropertyName("entries");
            writer.WriteStartArray();
            foreach (var e in entries)
            {
                WriteEntry(writer, e);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteEntry(Utf8JsonWriter writer, UserEntry e)
    {
        writer.WriteStartObject();
        writer.WriteString("id", e.Id);
        writer.WriteString("module", e.Module);
        writer.WriteString("kind", e.Kind.JsonString());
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

    /// <summary>
    /// Import a zip: merge newest-updated-wins; tombstones apply. Every entry is validated
    /// before the write transaction starts, so a malformed archive never partially applies.
    /// </summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public ImportStats ImportZip(string path)
    {
        string payload;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var file = zip.GetEntry("userdata.json")
                ?? throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: нет userdata.json");
            // Strict decoding like Rust read_to_string: invalid UTF-8 rejects the
            // archive instead of silently replacing bytes with U+FFFD inside user notes.
            byte[] bytes;
            using (var entryStream = file.Open())
            using (var memory = new MemoryStream())
            {
                entryStream.CopyTo(memory);
                bytes = memory.ToArray();
            }
            try
            {
                payload = new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException e)
            {
                throw new UserDataException(UserDataErrorKind.Io, "ввод-вывод: invalid utf-8 in userdata.json", e);
            }
        }
        catch (UserDataException)
        {
            throw;
        }
        catch (InvalidDataException e)
        {
            throw new UserDataException(UserDataErrorKind.Zip, "zip: " + e.Message, e);
        }
        catch (IOException e)
        {
            throw new UserDataException(UserDataErrorKind.Io, "ввод-вывод: " + e.Message, e);
        }
        return ImportJson(payload);
    }

    /// <summary>Import the JSON payload of a userdata archive.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    internal ImportStats ImportJson(string payload)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payload);
        }
        catch (JsonException e)
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, e.Message, e);
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (!TryGetString(root, "format", out var format) || format != "studybible-userdata")
            {
                throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: format");
            }
            // Archives of schemas 1–3 are accepted: new fields default.
            if (!TryGetString(root, "version", out var version) ||
                version is not ("1" or "2" or "3" or SchemaVersion))
            {
                throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: version");
            }
            var parsed = new List<UserEntry>();
            if (root.TryGetProperty("entries", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    parsed.Add(ParseEntry(item));
                }
            }
            var stats = new ImportStats();
            using var transaction = _connection.BeginTransaction();
            foreach (var e in parsed)
            {
                switch (Merge(e))
                {
                    case MergeOutcome.Added: stats.Added++; break;
                    case MergeOutcome.Updated: stats.Updated++; break;
                    case MergeOutcome.Skipped: stats.Skipped++; break;
                }
            }
            transaction.Commit();
            return stats;
        }
    }

    private static bool TryGetString(JsonElement el, string name, out string value)
    {
        value = "";
        if (!el.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        value = p.GetString() ?? "";
        return true;
    }

    private static string RequiredString(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String)
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry." + name);
        }
        return p.GetString() ?? "";
    }

    private static long RequiredInt(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt64(out var v))
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry." + name);
        }
        return v;
    }

    private static ushort RequiredU16(JsonElement el, string name)
    {
        var v = RequiredInt(el, name);
        if (v < 0 || v > ushort.MaxValue)
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry." + name);
        }
        return (ushort)v;
    }

    // serde semantics: defaults apply only when the field is ABSENT; a present field
    // with the wrong type, a non-integral number or an out-of-range value is malformed
    // and rejects the whole archive — otherwise a malformed tombstone (deleted:"x" → 0)
    // would resurrect deleted records or overwrite valid canon metadata in a merge.
    private static string OptString(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var p))
        {
            return "";
        }
        if (p.ValueKind != JsonValueKind.String)
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry." + name);
        }
        return p.GetString() ?? "";
    }

    private static long OptInt(JsonElement el, string name, long fallback)
    {
        if (!el.TryGetProperty(name, out var p))
        {
            return fallback;
        }
        if (p.ValueKind != JsonValueKind.Number || !p.TryGetInt64(out var v))
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry." + name);
        }
        return v;
    }

    private static ushort OptU16(JsonElement el, string name)
    {
        var v = OptInt(el, name, 0);
        if (v < 0 || v > ushort.MaxValue)
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry." + name);
        }
        return (ushort)v;
    }

    private static UserEntry ParseEntry(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry");
        }
        var kindText = RequiredString(el, "kind");
        if (!UserKindNames.TryParse(kindText, out var kind))
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry.kind");
        }
        var rev = OptInt(el, "rev", 0);
        if (rev < 0 || rev > uint.MaxValue)
        {
            throw new UserDataException(UserDataErrorKind.BadFormat, "не архив пользовательских данных: entry.rev");
        }
        return new UserEntry
        {
            Id = RequiredString(el, "id"),
            Module = RequiredString(el, "module"),
            Kind = kind,
            Book = RequiredString(el, "book"),
            Chapter = RequiredU16(el, "chapter"),
            Verse = RequiredU16(el, "verse"),
            Text = RequiredString(el, "text"),
            Context = OptString(el, "context"),
            Created = RequiredInt(el, "created"),
            Updated = RequiredInt(el, "updated"),
            Deleted = OptInt(el, "deleted", 0),
            Device = OptString(el, "device"),
            Rev = (uint)rev,
            Vrs = OptString(el, "vrs"),
            ModuleVer = OptString(el, "module_ver"),
            Frag = OptString(el, "frag"),
            CanonBook = OptString(el, "canon_book"),
            CanonCh1 = OptU16(el, "canon_ch1"),
            CanonV1 = OptU16(el, "canon_v1"),
            CanonCh2 = OptU16(el, "canon_ch2"),
            CanonV2 = OptU16(el, "canon_v2"),
        };
    }

    private enum MergeOutcome { Added, Updated, Skipped }

    /// <summary>Merge one record: the freshest updated wins.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    private MergeOutcome Merge(UserEntry e)
    {
        long? existing = null;
        using (var probe = Command("SELECT updated FROM entries WHERE id=@p0", e.Id))
        {
            var found = probe.ExecuteScalar();
            if (found is long u)
            {
                existing = u;
            }
        }
        if (existing is null)
        {
            Execute(_connection,
                "INSERT INTO entries VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18,@p19,@p20)",
                e.Id, e.Module, e.Kind.AsString(), e.Book, (long)e.Chapter, (long)e.Verse,
                e.Text, e.Context, e.Created, e.Updated, e.Deleted, e.Device, (long)e.Rev,
                e.Vrs, e.ModuleVer, e.CanonBook, (long)e.CanonCh1, (long)e.CanonV1,
                (long)e.CanonCh2, (long)e.CanonV2, e.Frag);
            return MergeOutcome.Added;
        }
        if (e.Updated > existing.Value)
        {
            Execute(_connection,
                "UPDATE entries SET module=@p1,kind=@p2,book=@p3,chapter=@p4,verse=@p5," +
                "text=@p6,context=@p7,created=@p8,updated=@p9,deleted=@p10," +
                "device=@p11,rev=@p12,vrs=@p13,module_ver=@p14," +
                "canon_book=@p15,canon_c1=@p16,canon_v1=@p17," +
                "canon_c2=@p18,canon_v2=@p19,frag=@p20 WHERE id=@p0",
                e.Id, e.Module, e.Kind.AsString(), e.Book, (long)e.Chapter, (long)e.Verse,
                e.Text, e.Context, e.Created, e.Updated, e.Deleted, e.Device, (long)e.Rev,
                e.Vrs, e.ModuleVer, e.CanonBook, (long)e.CanonCh1, (long)e.CanonV1,
                (long)e.CanonCh2, (long)e.CanonV2, e.Frag);
            return MergeOutcome.Updated;
        }
        return MergeOutcome.Skipped;
    }

    /// <summary>
    /// Export live records to Markdown (export only — spec/06). Grouping: module → record kind;
    /// orphans/deleted are not exported. The service pseudo-module * is skipped.
    /// </summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public int ExportMarkdown(string path)
    {
        var entries = All()
            .Where(e => e.Deleted == 0 && e.Module != "*" && e.Module != "settings" && e.Kind != UserKind.History)
            .OrderBy(e => e.Module, StringComparer.Ordinal)
            .ThenBy(e => e.Kind.AsString(), StringComparer.Ordinal)
            .ThenBy(e => e.Book, StringComparer.Ordinal)
            .ThenBy(e => e.Chapter)
            .ThenBy(e => e.Verse)
            .ToList();
        var titles = new Dictionary<UserKind, string>
        {
            [UserKind.Note] = "Заметки",
            [UserKind.Mark] = "Закладки",
            [UserKind.Highlight] = "Выделения",
            [UserKind.Tag] = "Теги",
        };
        var output = new StringBuilder("# Записи StudyBible\n\n");
        var module = "";
        var kind = "";
        foreach (var e in entries)
        {
            if (e.Module != module)
            {
                module = e.Module;
                kind = "";
                output.Append("## ").Append(module).Append("\n\n");
            }
            if (e.Kind.AsString() != kind)
            {
                kind = e.Kind.AsString();
                output.Append("### ").Append(titles.GetValueOrDefault(e.Kind, kind)).Append("\n\n");
            }
            var text = e.Text.Length == 0 ? "" : " — " + e.Text.Replace("\n", " ");
            output.Append("- **").Append(e.Book).Append(' ').Append(e.Chapter).Append(':').Append(e.Verse)
                .Append("**").Append(text).Append(" *(").Append(DateYmd(e.Created)).Append(")*\n");
        }
        File.WriteAllText(path, output.ToString());
        return entries.Count;
    }

    /// <summary>First n Unicode scalar values of a string — Rust chars().take(n);
    /// UTF-16 Take(n) would count surrogate halves and could split a pair.</summary>
    private static string TakeScalars(string text, int n)
    {
        var builder = new StringBuilder();
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count >= n)
            {
                break;
            }
            builder.Append(rune);
            count++;
        }
        return builder.ToString();
    }

    /// <summary>Quote a string as a JSON string literal without reflection-based serialization.</summary>
    private static string EscapeJsonString(string value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(value);
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>dd.MM.yyyy from unix milliseconds (Hinnant civil-from-days).</summary>
    internal static string DateYmd(long ms)
    {
        var z = DivEuclid(ms, 86_400_000) + 719_468;
        var era = DivEuclid(z, 146_097);
        var doe = z - era * 146_097;
        var yoe = (doe - doe / 1460 + doe / 36524 - doe / 146_096) / 365;
        var y = yoe + era * 400;
        var doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
        var mp = (5 * doy + 2) / 153;
        var d = doy - (153 * mp + 2) / 5 + 1;
        var m = mp < 10 ? mp + 3 : mp - 9;
        if (m <= 2) y++;
        return $"{d:00}.{m:00}.{y}";
    }

    private static long DivEuclid(long a, long b)
    {
        var q = a / b;
        if (a % b != 0 && ((a < 0) != (b < 0))) q--;
        return q;
    }

    /// <summary>
    /// Check and relink live records to the installed modules. resolve(id) opens the module
    /// by meta.id (null — module missing, record skipped). Logic: meta matches — fresh;
    /// module changed — look for context in the anchor verse, then in ±2 verses (found — move,
    /// not found — orphan). Records without context get a fragment of the current verse.
    /// </summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public RelinkStats Relink(Func<string, IRelinkModule?> resolve)
    {
        var stats = new RelinkStats();
        var modules = new Dictionary<string, IRelinkModule?>();
        foreach (var e in All())
        {
            if (e.Deleted != 0 || e.Module == "*" || e.Module == "settings" || e.Kind == UserKind.History)
            {
                continue;
            }
            if (!modules.TryGetValue(e.Module, out var module))
            {
                module = resolve(e.Module);
                modules[e.Module] = module;
            }
            if (module is null)
            {
                stats.Skipped++;
                continue;
            }
            stats.Checked++;
            var curVrs = module.Versification;
            var curVer = module.ModuleVer;
            // Fresh — meta matched and all fields in place; an empty canon
            // (stamped before stage А or without conversion) is completed.
            if (e.Vrs == curVrs && e.ModuleVer == curVer && e.Context.Length > 0 && e.CanonBook.Length > 0)
            {
                stats.Fresh++;
                continue;
            }
            if (!BookCode.TryCreate(e.Book, out var book))
            {
                stats.Orphaned.Add(e.Id);
                continue;
            }
            string VerseTextAt(ushort v) => module.VerseText(book, e.Chapter, v) ?? "";
            (VerseKey From, VerseKey To)? Canon(ushort verse) =>
                Versification.Builtin(curVrs) is { } vrs
                    ? CanonRange(vrs, new VerseKey(book, e.Chapter, verse))
                    : null;
            void Stamp(string ctx)
            {
                string cb = "";
                ushort c1 = 0, v1 = 0, c2 = 0, v2 = 0;
                if (Canon(e.Verse) is { } range)
                {
                    cb = range.From.Book.AsString();
                    c1 = range.From.Chapter;
                    v1 = range.From.Verse;
                    c2 = range.To.Chapter;
                    v2 = range.To.Verse;
                }
                Execute(_connection,
                    "UPDATE entries SET vrs=@p1, module_ver=@p2, context=@p3," +
                    "canon_book=@p4,canon_c1=@p5,canon_v1=@p6,canon_c2=@p7,canon_v2=@p8," +
                    "updated=@p9, device=@p10 WHERE id=@p0",
                    e.Id, curVrs, curVer, ctx, cb, (long)c1, (long)v1, (long)c2, (long)v2, Now(), _device);
            }
            var t = Now();
            if (e.Context.Length == 0)
            {
                // No context — record a fragment of the current verse.
                var fragment = TakeScalars(VerseTextAt(e.Verse), 40);
                Stamp(fragment);
                stats.Stamped++;
                continue;
            }
            if (VerseTextAt(e.Verse).Contains(e.Context, StringComparison.Ordinal))
            {
                Stamp(e.Context);
                stats.Stamped++;
                continue;
            }
            // Search the nearby verses of the same chapter.
            ushort? hit = null;
            for (var dv = -2; dv <= 2; dv++)
            {
                if (dv == 0) continue;
                var nv = (int)e.Verse + dv;
                if (nv < 1) continue;
                if (VerseTextAt((ushort)nv).Contains(e.Context, StringComparison.Ordinal))
                {
                    hit = (ushort)nv;
                    break;
                }
            }
            if (hit is { } movedTo)
            {
                string cb = "";
                ushort c1 = 0, v1 = 0, c2 = 0, v2 = 0;
                if (Canon(movedTo) is { } range)
                {
                    cb = range.From.Book.AsString();
                    c1 = range.From.Chapter;
                    v1 = range.From.Verse;
                    c2 = range.To.Chapter;
                    v2 = range.To.Verse;
                }
                Execute(_connection,
                    "UPDATE entries SET verse=@p1, vrs=@p2, module_ver=@p3," +
                    "canon_book=@p4,canon_c1=@p5,canon_v1=@p6,canon_c2=@p7,canon_v2=@p8," +
                    "updated=@p9, rev=rev+1, device=@p10 WHERE id=@p0",
                    e.Id, (long)movedTo, curVrs, curVer, cb, (long)c1, (long)v1, (long)c2, (long)v2, t, _device);
                stats.Moved++;
            }
            else
            {
                stats.Orphaned.Add(e.Id);
            }
        }
        // The orphans of the run go into meta (the Lost section in the UI);
        // every run rewrites the list.
        var orphansJson = "[" + string.Join(",", stats.Orphaned.Select(EscapeJsonString)) + "]";
        Execute(_connection, "INSERT OR REPLACE INTO meta VALUES('orphans', @p0)", orphansJson);
        return stats;
    }

    /// <summary>Ids of orphan records from the last Relink run.</summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public List<string> OrphanIds()
    {
        var s = MetaGet("orphans");
        if (s is null) return new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(s);
            return doc.RootElement.EnumerateArray()
                .Where(el => el.ValueKind == JsonValueKind.String)
                .Select(el => el.GetString() ?? "")
                .ToList();
        }
        catch (JsonException)
        {
            return new List<string>();
        }
    }

    /// <summary>
    /// Live records of modules OTHER than module whose canonical org range contains at least
    /// one of orgKeys. installed(meta.id) filters out records of uninstalled modules.
    /// </summary>
    [MethodImpl(MethodImplOptions.Synchronized)]
    public List<UserEntry> EntriesForeign(string module, IReadOnlyList<VerseKey> orgKeys, Func<string, bool> installed)
    {
        var output = new List<UserEntry>();
        if (orgKeys.Count == 0)
        {
            return output;
        }
        foreach (var e in All())
        {
            if (e.Deleted != 0 || e.Module == module || e.Module == "*" || e.Module == "settings" ||
                e.Kind == UserKind.History || e.CanonBook.Length == 0)
            {
                continue;
            }
            if (!installed(e.Module))
            {
                continue;
            }
            var hit = orgKeys.Any(k =>
                k.Book.AsString() == e.CanonBook &&
                (e.CanonCh1, e.CanonV1).CompareTo((k.Chapter, k.Verse)) <= 0 &&
                (k.Chapter, k.Verse).CompareTo((e.CanonCh2, e.CanonV2)) <= 0);
            if (hit)
            {
                output.Add(e);
            }
        }
        return output;
    }

    /// <summary>Backfill the canon range of live records with a known vrs (schema-3 migration).</summary>
    private static void BackfillCanon(SqliteConnection connection)
    {
        var rows = new List<(string Id, string Book, ushort Chapter, ushort Verse, string Vrs)>();
        using (var cmd = CommandOn(connection, "SELECT id, book, chapter, verse, vrs FROM entries WHERE deleted=0 AND vrs<>''"))
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add((reader.GetString(0), reader.GetString(1), (ushort)reader.GetInt64(2), (ushort)reader.GetInt64(3), reader.GetString(4)));
            }
        }
        foreach (var (id, bookText, chapter, verse, vrsName) in rows)
        {
            if (!BookCode.TryCreate(bookText, out var book) || Versification.Builtin(vrsName) is not { } vrs)
            {
                continue;
            }
            if (CanonRange(vrs, new VerseKey(book, chapter, verse)) is not { } range)
            {
                continue;
            }
            Execute(connection,
                "UPDATE entries SET canon_book=@p1,canon_c1=@p2,canon_v1=@p3,canon_c2=@p4,canon_v2=@p5 WHERE id=@p0",
                id, range.From.Book.AsString(), (long)range.From.Chapter, (long)range.From.Verse,
                (long)range.To.Chapter, (long)range.To.Verse);
        }
    }

    private static UserEntry RowToEntry(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Module = r.GetString(1),
        Kind = UserKindNames.TryParse(r.GetString(2), out var kind) ? kind : UserKind.Note,
        Book = r.GetString(3),
        Chapter = (ushort)r.GetInt64(4),
        Verse = (ushort)r.GetInt64(5),
        Text = r.GetString(6),
        Context = r.GetString(7),
        Created = r.GetInt64(8),
        Updated = r.GetInt64(9),
        Deleted = r.GetInt64(10),
        Device = r.GetString(11),
        Rev = (uint)r.GetInt64(12),
        Vrs = r.GetString(13),
        ModuleVer = r.GetString(14),
        CanonBook = r.GetString(15),
        CanonCh1 = (ushort)r.GetInt64(16),
        CanonV1 = (ushort)r.GetInt64(17),
        CanonCh2 = (ushort)r.GetInt64(18),
        CanonV2 = (ushort)r.GetInt64(19),
        Frag = r.GetString(20),
    };

    private SqliteCommand Command(string sql, params object?[] parameters) => CommandOn(_connection, sql, parameters);

    private static SqliteCommand CommandOn(SqliteConnection connection, string sql, params object?[] parameters)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        for (var i = 0; i < parameters.Length; i++)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = "@p" + i;
            p.Value = parameters[i] ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return cmd;
    }

    private static void Execute(SqliteConnection connection, string sql, params object?[] parameters)
    {
        using var cmd = CommandOn(connection, sql, parameters);
        cmd.ExecuteNonQuery();
    }

    private static string? ScalarString(SqliteConnection connection, string sql, params object?[] parameters)
    {
        using var cmd = CommandOn(connection, sql, parameters);
        return cmd.ExecuteScalar() as string;
    }

    private static (string Book, long Chapter)? ScalarPair(SqliteConnection connection, string sql)
    {
        using var cmd = CommandOn(connection, sql);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return (reader.GetString(0), reader.GetInt64(1));
    }
}
