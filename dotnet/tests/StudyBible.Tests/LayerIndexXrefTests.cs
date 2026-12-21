using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Oracle tests of the M2 layer/index/xref readers against the Rust contracts:
/// search.rs strong matrices (fast path ≡ scan, uW/suffix fallbacks), pack.rs
/// xrefs_pack golden bytes, orig_idx.rs decode_post goldens and postings semantics,
/// inject_layer_xrefs verse-boundary conversion.
/// </summary>
public class LayerIndexXrefTests : IDisposable
{
    private readonly List<string> _paths = new();

    public void Dispose()
    {
        foreach (var path in _paths)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    // ---------- fixture helpers ----------

    private string CreateModule(Action<SqliteConnection> fill, string metaExtra = "", string extraSchema = "")
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-m2-" + Guid.NewGuid().ToString("N") + ".sb");
        _paths.Add(path);
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
CREATE TABLE span_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id,chapter,block));
INSERT INTO meta VALUES('format_version','1'),('id','test-module'),('title','Test'),('language','ru'),('direction','ltr'),('versification','rsc'),('name_profile','syn'),('book_order','syn'),('version','1'),('required','pack'),('content_hash','abc123');
INSERT INTO books VALUES(1,'GEN',1,'Бытие');
INSERT INTO books VALUES(19,'PSA',19,'Псалмы');
INSERT INTO books VALUES(39,'MAL',39,'Малахия');
" + metaExtra + extraSchema);
        fill(db);
        Exec(db, "PRAGMA application_id=1396854065"); // 0x53424D31
        return path;
    }

    /// <summary>GEN chapter rows of it/search.rs SRC: the exact verses the Rust strong matrix runs against.</summary>
    private string CreateTextModule()
    {
        return CreateModule(db =>
        {
            Exec(db, "INSERT INTO verses VALUES(1,1,1,'В начале сотворил Бог небо и землю.'),(1,1,2,'Земля же была безвидна и пуста.'),(1,1,3,'И сказал Бог: да будет свет. И стал свет.'),(1,2,1,'Так совершены небо и земля.')");
        });
    }

    /// <summary>Strong layer fixture mirroring layer_with() of it/search.rs, with or without the derived objects.</summary>
    private string CreateStrongLayer((int Chapter, int Verse, int Word, string Strong)[] cells, bool derived = true, string extraMeta = "")
    {
        var schema = @"
CREATE TABLE links(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, word INTEGER NOT NULL,
    ref TEXT NOT NULL DEFAULT '', strong TEXT NOT NULL DEFAULT '', conf INTEGER NOT NULL DEFAULT 0,
    flags TEXT NOT NULL DEFAULT '', source TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, verse, word));
";
        if (derived)
        {
            schema += @"
CREATE TABLE links_extra(strong TEXT NOT NULL, book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, word INTEGER NOT NULL);
CREATE INDEX links_strong ON links(strong);
CREATE INDEX links_extra_strong ON links_extra(strong);
";
        }
        var meta = "INSERT INTO meta VALUES('kind','layer'),('id','a-strongs');".Replace("VALUES('kind'", "VALUES('kind'");
        return CreateModule(db =>
        {
            foreach (var (ch, verse, word, strong) in cells)
            {
                Exec(db, "INSERT INTO links VALUES(1,$c,$v,$w,'',$s,7,'flags','test')", ("$c", ch), ("$v", verse), ("$w", word), ("$s", strong));
                // derive.rs fill_links_extra: one row per non-first number of a multi-number cell.
                var parts = strong.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                foreach (var code in parts.Skip(1))
                {
                    if (derived)
                    {
                        Exec(db, "INSERT INTO links_extra VALUES($s,1,$c,$v,$w)", ("$s", code), ("$c", ch), ("$v", verse), ("$w", word));
                    }
                }
            }
        }, metaExtra: "INSERT INTO meta VALUES('kind','layer');" + extraMeta, extraSchema: schema);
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

    private static byte[] VarintBytes(params ulong[] values)
    {
        var output = new List<byte>();
        foreach (var value in values)
        {
            var v = value;
            while (true)
            {
                var b = (byte)(v & 0x7f);
                v >>= 7;
                if (v == 0)
                {
                    output.Add(b);
                    break;
                }
                output.Add((byte)(b | 0x80));
            }
        }
        return output.ToArray();
    }

    // ---------- strong key matrix (search.rs strong_key/strong_eq) ----------

    [Fact]
    public void Strong_key_parsing_matrix()
    {
        Assert.True(StrongKey.TryParse("H29", out var h29));
        Assert.True(StrongKey.TryParse("H0029", out var h0029));
        Assert.Equal(h29, h0029); // zero padding does not matter
        Assert.True(StrongKey.TryParse("h29g", out var lower));
        Assert.True(StrongKey.TryParse("H0029G", out var upper));
        Assert.Equal(lower, upper); // case does not matter
        Assert.Equal('G', upper.Suffix);

        // Lowercase v..z twins №22+ survive only at 4 digits and never merge upward.
        Assert.True(StrongKey.TryParse("H1254v", out var twin));
        Assert.Equal('v', twin.Suffix);
        Assert.NotEqual(twin, upper);
        Assert.True(StrongKey.TryParse("H1254V", out var capitalV));
        Assert.Equal('V', capitalV.Suffix);
        Assert.NotEqual(twin, capitalV);

        // Five-digit uW numbers parse; six digits do not.
        Assert.True(StrongKey.TryParse("G15100", out var uw));
        Assert.Equal(15100u, uw.Number);
        Assert.False(StrongKey.TryParse("G151000", out _));

        // Rejections.
        Assert.False(StrongKey.TryParse("X123", out _));
        Assert.False(StrongKey.TryParse("H", out _));
        Assert.False(StrongKey.TryParse("", out _));
        Assert.False(StrongKey.TryParse("H12AB", out _));
        Assert.False(StrongKey.TryParse(null, out _));
    }

    [Fact]
    public void Strong_suffix_matching_matrix()
    {
        Assert.True(StrongKey.TryParse("H1254", out var plain));
        Assert.True(StrongKey.TryParse("H1254A", out var suffixed));
        Assert.True(StrongKey.TryParse("H1254B", out var other));
        // Query without suffix covers any dStrong variant of the classic number.
        Assert.True(plain.Matches(suffixed));
        Assert.True(plain.Matches(plain));
        // A suffixed query is strict.
        Assert.False(suffixed.Matches(other));
        Assert.False(suffixed.Matches(plain));
        Assert.True(suffixed.Matches(suffixed));
        // Prefix letters never mix.
        Assert.True(StrongKey.TryParse("G1254", out var greek));
        Assert.False(plain.Matches(greek));
    }

    // ---------- strong fast path ≡ scan (it/search.rs strong_fast_path_matches_scan) ----------

    private static readonly (int Chapter, int Verse, int Word, string Strong)[] MatrixCells =
    {
        (1, 1, 0, "H1254A"),
        (1, 1, 1, "H1254A H0776G"),
        (1, 2, 0, "H0776G H1254A"),
        (1, 3, 0, "H0430G"),
        (2, 1, 0, "H1254"),
    };

    private static string Signature(IReadOnlyList<StrongHit> hits) =>
        string.Join("|", hits.Select(h => $"{h.Book} {h.Chapter}:{h.Verse} w={string.Join(",", h.Words)} «{h.Snippet}»"));

    [Fact]
    public void Strong_fast_path_matches_scan_oracle_matrix()
    {
        using var module = ModuleReader.Open(CreateTextModule());
        using var fastModule = ModuleReader.Open(CreateStrongLayer(MatrixCells, derived: true));
        using var scanModule = ModuleReader.Open(CreateStrongLayer(MatrixCells, derived: false));
        var fast = new StrongLayerReader(fastModule);
        var scan = new StrongLayerReader(scanModule);
        Assert.True(fast.HasStrongFastPath);
        Assert.False(scan.HasStrongFastPath);

        foreach (var code in new[] { "H1254A", "H1254", "H0776G", "H0430", "H9999" })
        {
            var a = StrongLayerReader.SearchStrongWindow(module, code, 0, int.MaxValue, scan);
            var b = StrongLayerReader.SearchStrongWindow(module, code, 0, int.MaxValue, fast);
            Assert.Equal(Signature(a), Signature(b));
        }
    }

    [Fact]
    public void Strong_search_absolute_expectations()
    {
        using var module = ModuleReader.Open(CreateTextModule());
        using var layerModule = ModuleReader.Open(CreateStrongLayer(MatrixCells, derived: false));
        var layer = new StrongLayerReader(layerModule);

        // H0430 without suffix covers H0430G — only verse 1:3.
        var hits = StrongLayerReader.SearchStrongWindow(module, "H0430", 0, 100, layer);
        var hit = Assert.Single(hits);
        Assert.Equal((ushort)1, hit.Chapter);
        Assert.Equal((ushort)3, hit.Verse);

        // H1254 without suffix covers H1254A everywhere: 1:1, 1:2 (second number of cell), 2:1.
        hits = StrongLayerReader.SearchStrongWindow(module, "H1254", 0, 100, layer);
        Assert.Equal(new[] { (1, 1), (1, 2), (2, 1) }, hits.Select(h => ((int)h.Chapter, (int)h.Verse)).ToArray());

        // Word indexes mark the exact w1 words in the snippet; sorted and deduplicated.
        var first = hits[0];
        Assert.Equal(new ushort[] { 0, 1 }, first.Words.ToArray());
        Assert.StartsWith("[в] [начале]", first.Snippet);

        // Unknown number — empty, not an error.
        Assert.Empty(StrongLayerReader.SearchStrongWindow(module, "H9999", 0, 100, layer));
        // Garbage query — empty, not an error.
        Assert.Empty(StrongLayerReader.SearchStrongWindow(module, "xyzzy", 0, 100, layer));
    }

    [Fact]
    public void Strong_search_window_offsets()
    {
        using var module = ModuleReader.Open(CreateTextModule());
        using var layerModule = ModuleReader.Open(CreateStrongLayer(MatrixCells, derived: false));
        var layer = new StrongLayerReader(layerModule);
        var all = StrongLayerReader.SearchStrongWindow(module, "H1254", 0, 100, layer);
        var page = StrongLayerReader.SearchStrongWindow(module, "H1254", 1, 1, layer);
        Assert.Equal(Signature(all.Skip(1).Take(1).ToList()), Signature(page));
    }

    [Fact]
    public void Strong_uW_zero_padding_fallback()
    {
        // G15100 exact matches nothing; the uW fallback G1510 answers (search.rs strong_chain).
        using var module = ModuleReader.Open(CreateTextModule());
        using var layerModule = ModuleReader.Open(CreateStrongLayer(new[] { (1, 1, 0, "G1510") }, derived: false));
        var layer = new StrongLayerReader(layerModule);
        var hits = StrongLayerReader.SearchStrongWindow(module, "G15100", 0, 100, layer);
        var hit = Assert.Single(hits);
        Assert.Equal((ushort)1, hit.Verse);
    }

    [Fact]
    public void Strong_suffix_falls_back_to_bare_number()
    {
        // Query H2300G, layer carries only H2300A — the bare-number pass still shows what exists.
        using var module = ModuleReader.Open(CreateTextModule());
        using var layerModule = ModuleReader.Open(CreateStrongLayer(new[] { (1, 2, 0, "H2300A") }, derived: false));
        var layer = new StrongLayerReader(layerModule);
        var hits = StrongLayerReader.SearchStrongWindow(module, "H2300G", 0, 100, layer);
        var hit = Assert.Single(hits);
        Assert.Equal((ushort)2, hit.Verse);
    }

    [Fact]
    public void Strong_noncanonical_layer_falls_back_to_scan()
    {
        // Lowercase cell escapes the case-sensitive GLOB index range; the fast pass at
        // offset 0 comes back empty and search_strong_window re-runs as a scan.
        using var module = ModuleReader.Open(CreateTextModule());
        using var layerModule = ModuleReader.Open(CreateStrongLayer(new[] { (1, 3, 0, "h0430g") }, derived: true));
        var layer = new StrongLayerReader(layerModule);
        Assert.True(layer.HasStrongFastPath);
        var hits = StrongLayerReader.SearchStrongWindow(module, "H0430", 0, 100, layer);
        var hit = Assert.Single(hits);
        Assert.Equal((ushort)3, hit.Verse);
    }

    [Fact]
    public void Strong_verse_zero_rows_never_ship()
    {
        using var module = ModuleReader.Open(CreateTextModule());
        using var layerModule = ModuleReader.Open(CreateStrongLayer(new[] { (1, 0, 0, "H0430") }, derived: false));
        var layer = new StrongLayerReader(layerModule);
        Assert.Empty(StrongLayerReader.SearchStrongWindow(module, "H0430", 0, 100, layer));
    }

    [Fact]
    public void Strong_module_own_markup_fallback_tokens_and_spans()
    {
        // No layer at all: the module's own tokens table answers; spans attrs are the last resort.
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO verses VALUES(1,1,1,'В начале.'),(1,1,2,'Земля же.')");
            Exec(db, "CREATE TABLE tokens(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, seq INTEGER NOT NULL, surface TEXT NOT NULL DEFAULT '', lemma TEXT NOT NULL DEFAULT '', strong TEXT NOT NULL DEFAULT '', morph TEXT NOT NULL DEFAULT '', gloss TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, verse, seq))");
            Exec(db, "INSERT INTO tokens VALUES(1,1,1,0,'В','','H07225','','')");
            Exec(db, "INSERT INTO tokens VALUES(1,1,2,0,'Земля','','H0776','','')");
        });
        using var module = ModuleReader.Open(path);
        var hits = StrongLayerReader.SearchStrongWindow(module, "H776", 0, 100, null);
        var hit = Assert.Single(hits);
        Assert.Equal((ushort)2, hit.Verse);
        Assert.Empty(hit.Words); // module fallback carries no w1 word indexes
        Assert.DoesNotContain("[", hit.Snippet);
    }

    [Fact]
    public void Strong_layer_fit_requires_target_id_hash_and_tokenizer()
    {
        using var module = ModuleReader.Open(CreateTextModule());
        var fit = CreateStrongLayer(Array.Empty<(int, int, int, string)>(), derived: false,
            extraMeta: "INSERT INTO meta VALUES('target_id','test-module');INSERT INTO meta VALUES('target_hash','abc123');INSERT INTO meta VALUES('tokenizer','w1');");
        using var fitModule = ModuleReader.Open(fit);
        Assert.True(new StrongLayerReader(fitModule).Fits(module));

        var stale = CreateStrongLayer(Array.Empty<(int, int, int, string)>(), derived: false,
            extraMeta: "INSERT INTO meta VALUES('target_id','test-module');INSERT INTO meta VALUES('target_hash','other');INSERT INTO meta VALUES('tokenizer','w1');");
        using var staleModule = ModuleReader.Open(stale);
        Assert.False(new StrongLayerReader(staleModule).Fits(module));
    }

    [Fact]
    public void Links_read_ordered_with_fields_and_absent_table_is_empty()
    {
        using var layerModule = ModuleReader.Open(CreateStrongLayer(MatrixCells, derived: false));
        var layer = new StrongLayerReader(layerModule);
        var links = layer.ReadLinks("GEN", 1);
        Assert.Equal(4, links.Count);
        Assert.Equal((ushort)1, links[0].Verse);
        Assert.Equal((ushort)0, links[0].Word);
        Assert.Equal("H1254A", links[0].Strong);
        Assert.Equal((byte)7, links[0].Conf);
        Assert.Equal("flags", links[0].Flags);
        Assert.Equal("test", links[0].Source);
        // Ordered by verse, word.
        Assert.True(links.Zip(links.Skip(1)).All(p =>
            (p.First.Verse, p.First.Word).CompareTo((p.Second.Verse, p.Second.Word)) < 0));

        using var plainModule = ModuleReader.Open(CreateTextModule());
        var none = new StrongLayerReader(plainModule);
        Assert.False(none.HasLinks);
        Assert.Empty(none.ReadLinks("GEN", 1));
    }

    // ---------- xref pack blobs (pack.rs encode_xrefs/decode_xrefs) ----------

    /// <summary>Golden blob: pool [PSA, MAL], entry1 PSA 22:16 seg 2 votes 3, entry2 MAL 4:1 → 4:2 votes 5.</summary>
    private static byte[] GoldenXrefBlob()
    {
        var bytes = new List<byte>();
        bytes.AddRange(VarintBytes(2, 3)); // pool count 2, len(PSA)=3
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("PSA"));
        bytes.AddRange(VarintBytes(3));
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("MAL"));
        bytes.AddRange(VarintBytes(2)); // entry count
        bytes.Add(0x00); // flags: no range end
        bytes.AddRange(VarintBytes(0, 22, 16, 2, 3));
        bytes.Add(0x01); // flags: range end present
        bytes.AddRange(VarintBytes(1, 4, 1, 0, 1, 4, 2, 0, 5));
        return bytes.ToArray();
    }

    [Fact]
    public void Xref_pack_blob_decodes_golden_bytes()
    {
        var entries = PackReader.DecodeXrefs(GoldenXrefBlob());
        Assert.Equal(2, entries.Count);
        Assert.Equal("PSA", entries[0].ToBook);
        Assert.Equal((ushort)22, entries[0].ToChapter);
        Assert.Equal((ushort)16, entries[0].ToVerse);
        Assert.Equal((byte)2, entries[0].ToSegment);
        Assert.Null(entries[0].EndBook);
        Assert.Equal(3, entries[0].Votes);
        Assert.Equal("MAL", entries[1].ToBook);
        Assert.Equal((ushort)4, entries[1].EndChapter);
        Assert.Equal((ushort)2, entries[1].EndVerse);
        Assert.Equal((byte)0, entries[1].EndSegment);
        Assert.Equal(5, entries[1].Votes);
    }

    [Fact]
    public void Xref_pack_malformed_blobs_are_errors()
    {
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeXrefs(new byte[] { 0x80 })); // truncated varint
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeXrefs(Array.Empty<byte>())); // empty
        // Pool index beyond the pool.
        var bad = new List<byte>();
        bad.AddRange(VarintBytes(1, 3));
        bad.AddRange(System.Text.Encoding.UTF8.GetBytes("PSA"));
        bad.AddRange(VarintBytes(1));
        bad.Add(0x00);
        bad.AddRange(VarintBytes(7, 22, 16, 0, 1));
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeXrefs(bad.ToArray()));
    }

    private string CreateXrefLayer(byte[][] blobs, bool withTable = true, bool fillRows = true, string extraSchema = "")
    {
        var schema = withTable
            ? "CREATE TABLE xrefs_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id, chapter, verse));" + extraSchema
            : extraSchema;
        return CreateModule(db =>
        {
            if (withTable && fillRows)
            {
                for (var i = 0; i < blobs.Length; i++)
                {
                    Exec(db, "INSERT INTO xrefs_pack VALUES(19,9,$v,$b)", ("$v", i + 1), ("$b", blobs[i]));
                }
            }
        }, extraSchema: schema);
    }

    [Fact]
    public void Xref_targets_roundtrip_and_verse_ordering()
    {
        using var layer = ModuleReader.Open(CreateXrefLayer(new[] { GoldenXrefBlob() }));
        var reader = new XrefReader(layer);
        Assert.True(reader.HasXrefTargets);
        var targets = reader.ReadXrefTargets("PSA", 9);
        Assert.Equal(2, targets.Count);
        Assert.Equal((ushort)1, targets[0].Verse);
        Assert.Equal("PSA", targets[0].To.Book.AsString());
        Assert.Equal((ushort)22, targets[0].To.Chapter);
        Assert.Equal((byte)2, targets[0].To.Segment);
        Assert.Null(targets[0].End);
        Assert.Equal(3, targets[0].Votes);
        Assert.Equal("MAL", targets[1].To.Book.AsString());
        Assert.Equal((ushort)2, targets[1].End!.Value.Verse);
    }

    [Fact]
    public void Xref_invalid_book_code_in_blob_is_corrupt_error()
    {
        // Same layout as the golden blob but the pool carries a non-catalog code.
        var bytes = new List<byte>();
        bytes.AddRange(VarintBytes(1, 3));
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("zzz"));
        bytes.AddRange(VarintBytes(1));
        bytes.Add(0x00);
        bytes.AddRange(VarintBytes(0, 22, 16, 0, 1));
        using var layer = ModuleReader.Open(CreateXrefLayer(new[] { bytes.ToArray() }));
        var reader = new XrefReader(layer);
        var error = Assert.Throws<ModuleException>(() => reader.ReadXrefTargets("PSA", 9));
        Assert.Equal(ModuleErrorKind.BadFormat, error.Kind);
    }

    [Fact]
    public void Xref_absent_and_empty_table_are_legal_empty_results()
    {
        // Table missing entirely.
        using var noTable = ModuleReader.Open(CreateXrefLayer(Array.Empty<byte[]>(), withTable: false));
        var none = new XrefReader(noTable);
        Assert.False(none.HasXrefTargets);
        Assert.Empty(none.ReadXrefTargets("PSA", 9));

        // Table present but empty — Rust has_pack treats it as absent.
        using var emptyTable = ModuleReader.Open(CreateXrefLayer(Array.Empty<byte[]>(), withTable: true, fillRows: false));
        var empty = new XrefReader(emptyTable);
        Assert.False(empty.HasXrefTargets);
        Assert.Empty(empty.ReadXrefTargets("PSA", 9));
    }

    [Fact]
    public void Xref_meta_rows_read_and_missing_table_is_empty()
    {
        var withMeta = CreateXrefLayer(new[] { GoldenXrefBlob() },
            extraSchema: "CREATE TABLE xrefs_meta(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, meta TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));");
        // fill meta row after creation
        using (var db = new SqliteConnection("Data Source=" + withMeta))
        {
            db.Open();
            Exec(db, "INSERT INTO xrefs_meta VALUES(19,9,1,'[{\"tb\":\"PSA\",\"v\":5}]')");
        }
        using var layer = ModuleReader.Open(withMeta);
        var reader = new XrefReader(layer);
        var rows = reader.ReadXrefMeta("PSA", 9);
        var row = Assert.Single(rows);
        Assert.Equal((ushort)1, row.Verse);
        Assert.Contains("\"v\":5", row.Meta);

        using var plain = ModuleReader.Open(CreateXrefLayer(new[] { GoldenXrefBlob() }));
        Assert.Empty(new XrefReader(plain).ReadXrefMeta("PSA", 9));
    }

    [Fact]
    public void Xref_target_labels_format()
    {
        var eng = Versification.Builtin("eng")!;
        // Identity conversion eng→eng keeps the oracle formatting visible.
        var single = new XrefTarget(1, new VerseKey(BookCode.Create("PSA"), 22, 16, 2), null, 1);
        Assert.Equal(new[] { "Ps 22:16b" }, XrefReader.TargetLabels(eng, eng, single).ToArray());

        var sameChapter = new XrefTarget(1, new VerseKey(BookCode.Create("PSA"), 22, 16),
            new VerseKey(BookCode.Create("PSA"), 22, 17), 1);
        Assert.Equal(new[] { "Ps 22:16-17" }, XrefReader.TargetLabels(eng, eng, sameChapter).ToArray());

        var crossBook = new XrefTarget(1, new VerseKey(BookCode.Create("PSA"), 2, 7),
            new VerseKey(BookCode.Create("ACT"), 13, 33), 1);
        Assert.Equal(new[] { "Ps 2:7 – Acts 13:33" }, XrefReader.TargetLabels(eng, eng, crossBook).ToArray());
    }

    [Fact]
    public void Xref_merge_drops_targets_converted_outside_the_chapter()
    {
        // eng Malachi 4 is org Malachi 3:19+ (inject_layer_xrefs oracle comment): reading
        // the org grid at chapter 4, the eng-4 source rows convert into chapter 3 and drop.
        // (rsc shares the eng adaptation line MAL 4:1-6 = MAL 3:19-24, so eng->rsc is
        // an identity here; org is the grid where the chapter actually moves.)
        var bytes = new List<byte>();
        bytes.AddRange(VarintBytes(1, 3));
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("MAL"));
        bytes.AddRange(VarintBytes(1));
        bytes.Add(0x00);
        bytes.AddRange(VarintBytes(0, 4, 1, 0, 1)); // target MAL 4:1 eng coordinates
        var layerPath = CreateModule(db =>
        {
            Exec(db, "CREATE TABLE xrefs_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id, chapter, verse))");
            Exec(db, "INSERT INTO xrefs_pack VALUES(39,4,1,$b)", ("$b", bytes.ToArray()));
        });
        using var layer = ModuleReader.Open(layerPath);
        // Reading chapter 4 of the org grid: source eng Mal 4:1 converts to org Mal 3:19 — dropped.
        Assert.Empty(XrefReader.MergeLayerXrefs(layer, "org", "MAL", 4));
        // Reading chapter 3 of the org grid: the row is stored in eng chapter 4, not 3 — still empty.
        Assert.Empty(XrefReader.MergeLayerXrefs(layer, "org", "MAL", 3));
    }

    [Fact]
    public void Xref_merge_keeps_same_chapter_conversions_with_text_fallback()
    {
        // Legacy text rows (no xrefs_pack): eng→eng identity keeps every row in place.
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO spans VALUES(19,9,0,1,'x',NULL,5,NULL,NULL,'','','+','Ps 22:16')");
            Exec(db, "INSERT INTO spans VALUES(19,9,0,2,'x',NULL,7,NULL,NULL,'','','+','Ps 22:17')");
        });
        using var layer = ModuleReader.Open(path);
        var merged = XrefReader.MergeLayerXrefs(layer, "eng", "PSA", 9);
        Assert.Equal(2, merged.Count);
        Assert.Equal((ushort)5, merged[0].Verse);
        Assert.Equal("Ps 22:16", merged[0].Text);
        Assert.Equal((ushort)7, merged[1].Verse);
    }

    // ---------- original-language index (orig_idx.rs) ----------

    [Fact]
    public void Decode_postings_golden_matrix()
    {
        Assert.Equal(new ulong[] { 5 }, OriginalIndexReader.DecodePostings(new byte[] { 5 }));
        Assert.Equal(new ulong[] { 5, 138 }, OriginalIndexReader.DecodePostings(new byte[] { 5, 0x85, 0x01 }));
        Assert.Empty(OriginalIndexReader.DecodePostings(Array.Empty<byte>()));
    }

    [Fact]
    public void Parse_wid_matrix()
    {
        var parsed = OriginalIndexReader.ParseWid("Gen.1.1#03");
        Assert.NotNull(parsed);
        Assert.Equal(1, parsed.Value.BookId); // GEN order_list
        Assert.Equal(1, parsed.Value.Chapter);
        Assert.Equal("03", parsed.Value.WordNumber);
        Assert.Null(OriginalIndexReader.ParseWid("no hash at all"));
        Assert.Null(OriginalIndexReader.ParseWid("Gen.x.1#03"));
        Assert.Null(OriginalIndexReader.ParseWid("Xxx.1.1#03"));
    }

    /// <summary>Small idx module: two verses, three tokens, hand-encoded exactly as build_orig_idx.py does.</summary>
    private string CreateIdxModule(bool malformedBlob = false)
    {
        return CreateModule(db =>
        {
            Exec(db, @"
CREATE TABLE idx_fwd(book_id INTEGER, chapter INTEGER, verse INTEGER, blob BLOB);
CREATE TABLE idx_off(row INTEGER PRIMARY KEY, book_id INTEGER, chapter INTEGER, verse INTEGER, first INTEGER, n INTEGER);
CREATE TABLE idx_dict(field TEXT, vid INTEGER, text TEXT, PRIMARY KEY(field, vid));
CREATE TABLE idx_post(field TEXT, vid INTEGER, blob BLOB, PRIMARY KEY(field, vid));
");
            // Verse 1:1 — two tokens: wnum 01 strong H1254, wnum 02 strong H0430.
            // Verse 1:2 — one token: wnum 01 strong H1254.
            byte[] Fwd(params long[][] rows)
            {
                var bytes = new List<byte>();
                bytes.AddRange(VarintBytes((ulong)rows.Length));
                foreach (var row in rows)
                {
                    bytes.AddRange(VarintBytes(row.Select(x => (ulong)x).ToArray()));
                }
                return bytes.ToArray();
            }
            // dict ids: wnum 1→'01', 2→'02'; strong 1→'H1254', 2→'H0430'.
            Exec(db, "INSERT INTO idx_dict VALUES('wnum',1,'01'),('wnum',2,'02'),('strong',1,'H1254'),('strong',2,'H0430'),('lemma',1,'bara'),('morph',1,'Vqp3ms'),('gloss',1,'created'),('eid',1,'God@Gen.1.1'),('sns',1,'1')");
            var v1 = malformedBlob
                ? new byte[] { 2, 1 } // count 2 then a truncated first row — a corrupt blob
                : Fwd(new[] { new long[] { 1, 1, 1, 1, 1, 1, 1 }, new long[] { 2, 0, 2, 0, 0, 0, 0 } });
            var v2 = Fwd(new[] { new long[] { 1, 0, 1, 0, 0, 0, 0 } });
            Exec(db, "INSERT INTO idx_fwd VALUES(1,1,1,$b)", ("$b", v1));
            Exec(db, "INSERT INTO idx_fwd VALUES(1,1,2,$b)", ("$b", v2));
            // token ordinals: verse 1:1 first=0 n=2; verse 1:2 first=2 n=1.
            Exec(db, "INSERT INTO idx_off VALUES(0,1,1,1,0,2),(1,1,1,2,2,1)");
            // postings of strong vid 1 (H1254): token ordinals 0 and 2 → deltas 0, 2.
            Exec(db, "INSERT INTO idx_post VALUES('strong',1,$b)", ("$b", VarintBytes(0, 2)));
        });
    }

    [Fact]
    public void Orig_tokens_read_back_by_wid()
    {
        using var idx = ModuleReader.Open(CreateIdxModule());
        var reader = new OriginalIndexReader(idx);
        var tokens = reader.ReadOrigTokens("Gen.1.1#01");
        var token = Assert.Single(tokens);
        Assert.Equal("H1254", token.Strong);
        Assert.Equal("Vqp3ms", token.Morph);
        Assert.Equal("bara", token.Lemma);
        Assert.Equal("created", token.Gloss);
        Assert.Equal("God@Gen.1.1", token.Eid);
        Assert.Equal("1", token.Sns);

        // wnum 02 of the same verse: only strong H0430, other fields empty (vid 0).
        tokens = reader.ReadOrigTokens("Gen.1.1#02");
        token = Assert.Single(tokens);
        Assert.Equal("H0430", token.Strong);
        Assert.Equal(string.Empty, token.Lemma);

        // Unknown wid / unknown verse — legal empty.
        Assert.Empty(reader.ReadOrigTokens("Gen.1.1#99"));
        Assert.Empty(reader.ReadOrigTokens("Gen.5.5#01"));
        Assert.Throws<ModuleException>(() => reader.ReadOrigTokens("garbage"));
    }

    [Fact]
    public void Orig_malformed_fwd_blob_is_error_not_empty()
    {
        using var idx = ModuleReader.Open(CreateIdxModule(malformedBlob: true));
        var reader = new OriginalIndexReader(idx);
        Assert.Throws<InvalidDataException>(() => reader.ReadOrigTokens("Gen.1.1#01"));
    }

    [Fact]
    public void Orig_occurrences_dedupe_skip_window_and_convert()
    {
        // Separate, controlled fixture: postings hit tokens of verse 1:1 twice (dedupe),
        // verse 0 never ships, windowing applies.
        var path = CreateModule(db =>
        {
            Exec(db, @"
CREATE TABLE idx_fwd(book_id INTEGER, chapter INTEGER, verse INTEGER, blob BLOB);
CREATE TABLE idx_off(row INTEGER PRIMARY KEY, book_id INTEGER, chapter INTEGER, verse INTEGER, first INTEGER, n INTEGER);
CREATE TABLE idx_dict(field TEXT, vid INTEGER, text TEXT, PRIMARY KEY(field, vid));
CREATE TABLE idx_post(field TEXT, vid INTEGER, blob BLOB, PRIMARY KEY(field, vid));
");
            Exec(db, "INSERT INTO idx_dict VALUES('strong',1,'H1254')");
            // tokens: 0,1 in verse 1:0 (superscription), 2,3 in verse 1:1, 4 in verse 1:2, 5 in verse 2:1.
            Exec(db, "INSERT INTO idx_off VALUES(0,1,1,0,0,2),(1,1,1,1,2,2),(2,1,1,2,4,1),(3,1,2,1,5,1)");
            // posting deltas for ordinals 0,1,2,3,4,5 → 0,1,1,1,1,1.
            Exec(db, "INSERT INTO idx_post VALUES('strong',1,$b)", ("$b", VarintBytes(0, 1, 1, 1, 1, 1)));
        });
        using var idx = ModuleReader.Open(path);
        var reader = new OriginalIndexReader(idx);
        var hits = reader.Occurrences("strong", "H1254", 0, 100);
        // Verse 0 dropped; tokens 2,3 of verse 1:1 deduplicated; canonical order kept.
        Assert.Equal(new[] { (1, 1), (1, 2), (2, 1) }, hits.Select(h => ((int)h.Chapter, (int)h.Verse)).ToArray());
        Assert.Equal("GEN", hits[0].Book);

        // Windowing.
        Assert.Equal(new[] { (1, 2) }, reader.Occurrences("strong", "H1254", 1, 1).Select(h => ((int)h.Chapter, (int)h.Verse)).ToArray());

        // Missing value — legal empty; unindexed field — caller error.
        Assert.Empty(reader.Occurrences("strong", "H9999", 0, 100));
        Assert.Empty(reader.Occurrences("lemma", "missing", 0, 100));
        Assert.Throws<ArgumentException>(() => reader.Occurrences("bogus", "x", 0, 100));
    }

    [Fact]
    public void Orig_occurrences_absent_tables_are_legal_empty()
    {
        // A module without any idx table: reads as empty, never as corruption (Rust .ok() swallows).
        using var plain = ModuleReader.Open(CreateTextModule());
        var reader = new OriginalIndexReader(plain);
        Assert.Empty(reader.Occurrences("strong", "H1254", 0, 100));
        Assert.Empty(reader.ReadOrigTokens("Gen.1.1#01"));
    }

    [Fact]
    public void Orig_occurrences_snippet_from_translation_module()
    {
        var idxPath = CreateModule(db =>
        {
            Exec(db, @"
CREATE TABLE idx_fwd(book_id INTEGER, chapter INTEGER, verse INTEGER, blob BLOB);
CREATE TABLE idx_off(row INTEGER PRIMARY KEY, book_id INTEGER, chapter INTEGER, verse INTEGER, first INTEGER, n INTEGER);
CREATE TABLE idx_dict(field TEXT, vid INTEGER, text TEXT, PRIMARY KEY(field, vid));
CREATE TABLE idx_post(field TEXT, vid INTEGER, blob BLOB, PRIMARY KEY(field, vid));
");
            Exec(db, "INSERT INTO idx_dict VALUES('strong',1,'H1254')");
            Exec(db, "INSERT INTO idx_off VALUES(0,1,1,1,0,1)");
            Exec(db, "INSERT INTO idx_post VALUES('strong',1,$b)", ("$b", VarintBytes(0)));
        });
        var translationPath = CreateModule(db =>
        {
            Exec(db, "INSERT INTO verses VALUES(1,1,1,'In the beginning God created.')");
        });
        using var idx = ModuleReader.Open(idxPath);
        using var translation = ModuleReader.Open(translationPath);
        var hits = new OriginalIndexReader(idx).Occurrences("strong", "H1254", 0, 100, translation);
        var hit = Assert.Single(hits);
        Assert.Equal("In the beginning God created.", hit.Snippet);
    }

    [Fact]
    public void Xref_invalid_end_book_degrades_to_single_verse_target()
    {
        // Deliberate oracle asymmetry (module.rs:1465-1471): an invalid END book code of the
        // range is not an error — end binds the Option directly, so the target survives as a
        // single verse with End null. Only the `to` coordinate is a hard corrupt error.
        var bytes = new List<byte>();
        bytes.AddRange(VarintBytes(2, 3));
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("PSA"));
        bytes.AddRange(VarintBytes(3));
        bytes.AddRange(System.Text.Encoding.UTF8.GetBytes("zzz")); // format-invalid book code
        bytes.AddRange(VarintBytes(1)); // one entry
        bytes.Add(0x01); // flags: range end present
        bytes.AddRange(VarintBytes(0, 22, 16, 0, 1, 4, 1, 0, 3)); // to PSA 22:16, end zzz 4:1, votes 3
        using var layer = ModuleReader.Open(CreateXrefLayer(new[] { bytes.ToArray() }));
        var reader = new XrefReader(layer);
        var target = Assert.Single(reader.ReadXrefTargets("PSA", 9));
        Assert.Equal("PSA", target.To.Book.AsString());
        Assert.Equal((ushort)22, target.To.Chapter);
        Assert.Equal((ushort)16, target.To.Verse);
        Assert.Null(target.End);
        Assert.Equal(3, target.Votes);
    }

    [Fact]
    public void Strong_window_offset_plus_limit_overflow_scans_fully()
    {
        // Rust offset.saturating_add(limit): offset=1, limit=int.MaxValue must not overflow
        // into a negative `want` — the scan covers the corpus fully and the page is every
        // hit after the first, not an empty list.
        using var module = ModuleReader.Open(CreateTextModule());
        using var layerModule = ModuleReader.Open(CreateStrongLayer(MatrixCells, derived: false));
        var layer = new StrongLayerReader(layerModule);
        var all = StrongLayerReader.SearchStrongWindow(module, "H1254", 0, 100, layer);
        Assert.True(all.Count >= 2);
        var page = StrongLayerReader.SearchStrongWindow(module, "H1254", 1, int.MaxValue, layer);
        Assert.NotEmpty(page);
        Assert.Equal(Signature(all.Skip(1).ToList()), Signature(page));
    }

    [Fact]
    public void Orig_fwd_count_over_int63_is_error_not_silent_empty()
    {
        // count = 2^63: the loop guard compares in ulong — the first row read then hits the
        // truncated blob and throws, mirroring the oracle; the pre-fix signed cast read the
        // same blob as a legal empty result.
        var path = CreateModule(db =>
        {
            Exec(db, "CREATE TABLE idx_fwd(book_id INTEGER, chapter INTEGER, verse INTEGER, blob BLOB)");
            Exec(db, "CREATE TABLE idx_dict(field TEXT, vid INTEGER, text TEXT, PRIMARY KEY(field, vid))");
            Exec(db, "INSERT INTO idx_dict VALUES('wnum',1,'01')");
            Exec(db, "INSERT INTO idx_fwd VALUES(1,1,1,$b)", ("$b", VarintBytes(1UL << 63)));
        });
        using var idx = ModuleReader.Open(path);
        var reader = new OriginalIndexReader(idx);
        Assert.Throws<InvalidDataException>(() => reader.ReadOrigTokens("Gen.1.1#01"));
    }
}
