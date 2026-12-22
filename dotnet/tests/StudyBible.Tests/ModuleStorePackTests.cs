using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// M1 oracle tests: defensive open surface, token/alignment/xref pack decoding
/// against golden bytes produced by the Rust encoder (pack.rs encode_*), malformed
/// input behavior, and pack-vs-row fallback semantics of the module reader.
/// </summary>
public class ModuleStorePackTests
{
    // Golden blobs below are exact output of crates/studybible-store pack.rs encode_*
    // for the same entries (oracle: /tmp/packoracle run, recorded in the M1 journal).
    private const string TokensGoldenHex = "0901610002483101780362c3ab026c650b4837323235204831323534065448383830340c696e2d626567696e6e696e6702000001020103010405060708";
    private const string AlignGoldenHex = "0002010203c80100ffff03";
    private const string XrefsGoldenHex = "020347454e0345584f020000010200050101140b0101140c00ac02";

    private static byte[] Hex(string hex)
    {
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        }
        return bytes;
    }

    private static byte[] Varint(params ulong[] values)
    {
        var bytes = new List<byte>();
        foreach (var value in values)
        {
            var v = value;
            do
            {
                var b = (byte)(v & 0x7f);
                v >>= 7;
                if (v != 0)
                {
                    b |= 0x80;
                }
                bytes.Add(b);
            }
            while (v != 0);
        }
        return bytes.ToArray();
    }

    [Fact]
    public void Decodes_tokens_golden_bytes_from_rust_encoder()
    {
        var entries = PackReader.DecodeTokens(Hex(TokensGoldenHex));
        Assert.Equal(2, entries.Count);
        Assert.Equal((ushort)0, entries[0].Seq);
        Assert.Equal("a", entries[0].Surface);
        Assert.Equal("", entries[0].Lemma);
        Assert.Equal("H1", entries[0].Strong);
        Assert.Equal("", entries[0].Morph);
        Assert.Equal("x", entries[0].Gloss);
        Assert.Equal((ushort)1, entries[1].Seq);
        Assert.Equal("bë", entries[1].Surface);
        Assert.Equal("le", entries[1].Lemma);
        Assert.Equal("H7225 H1254", entries[1].Strong);
        Assert.Equal("TH8804", entries[1].Morph);
        Assert.Equal("in-beginning", entries[1].Gloss);
    }

    [Fact]
    public void Decodes_align_golden_bytes_from_rust_encoder()
    {
        var entries = PackReader.DecodeAlign(Hex(AlignGoldenHex));
        Assert.Equal(2, entries.Count);
        Assert.Equal((ushort)1, entries[0].TokenSeq);
        Assert.Equal((ushort)2, entries[0].Block);
        Assert.Equal((ushort)3, entries[0].Span);
        Assert.Equal((ushort)200, entries[1].TokenSeq);
        Assert.Equal((ushort)0, entries[1].Block);
        Assert.Equal((ushort)65535, entries[1].Span);
    }

    [Fact]
    public void Decodes_xrefs_golden_bytes_from_rust_encoder()
    {
        var entries = PackReader.DecodeXrefs(Hex(XrefsGoldenHex));
        Assert.Equal(2, entries.Count);
        Assert.Equal("GEN", entries[0].ToBook);
        Assert.Equal((ushort)1, entries[0].ToChapter);
        Assert.Equal((ushort)2, entries[0].ToVerse);
        Assert.Equal((byte)0, entries[0].ToSegment);
        Assert.Null(entries[0].EndBook);
        Assert.Equal(5, entries[0].Votes);
        Assert.Equal("EXO", entries[1].ToBook);
        Assert.Equal((ushort)20, entries[1].ToChapter);
        Assert.Equal((ushort)11, entries[1].ToVerse);
        Assert.Equal((byte)1, entries[1].ToSegment);
        Assert.Equal("EXO", entries[1].EndBook);
        Assert.Equal((ushort)20, entries[1].EndChapter);
        Assert.Equal((ushort)12, entries[1].EndVerse);
        Assert.Equal((byte)0, entries[1].EndSegment);
        Assert.Equal(300, entries[1].Votes);
    }

    [Fact]
    public void Decodes_spans_golden_bytes_from_rust_encoder()
    {
        // Same entries as the oracle: two verse slices and one header text span.
        var entries = PackReader.DecodeSpans(Hex("0502776a0b7374726f6e673d2247312200017312d097d0b0d0b3d0bed0bbd0bed0b2d0bed0ba0303010100030001030301030102020405030204"));
        Assert.Equal(3, entries.Count);
        Assert.Equal((ushort)1, entries[0].Seq);
        Assert.Equal((ushort)1, entries[0].Verse);
        Assert.Equal((uint)0, entries[0].Start);
        Assert.Equal((uint)3, entries[0].Len);
        Assert.Equal("wj", entries[0].Style);
        Assert.Equal("strong=\"G1\"", entries[0].Attrs);
        Assert.Equal("", entries[0].Text);
        Assert.Equal((ushort)3, entries[1].Seq);
        Assert.Null(entries[2].Verse);
        Assert.Null(entries[2].Start);
        Assert.Equal("s", entries[2].Style);
        Assert.Equal("Заголовок", entries[2].Text);
    }

    [Fact]
    public void Pack_decoders_reject_truncated_and_malformed_blobs()
    {
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeTokens(Array.Empty<byte>()));
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeAlign(new byte[] { 1, 0 }));
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeXrefs(new byte[] { 0x80 }));
        // Pool index past the end of the pool: one pool string, one token referencing index 9.
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeTokens(new byte[]
        {
            1, 1, (byte)'a', // pool: one string "a"
            1,               // one entry
            0, 9, 0, 0, 0, 0 // seq 0, surface = pool[9] — out of range
        }));
        // Oversized entry count.
        var huge = new byte[] { 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F };
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(huge));
        // Non-UTF-8 pool string.
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeXrefs(new byte[]
        {
            1, 1, 0xFF, // pool: one invalid-UTF-8 string
            0          // zero entries — decoding must already have failed
        }));
    }

    [Fact]
    public void Pack_rejects_varint_over_64_bits()
    {
        // Ten-byte varint whose tenth byte carries a value above 1.
        var blob = new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x02 };
        var e = Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(blob));
        Assert.Equal("pack: varint over 64 bits", e.Message);
    }

    [Fact]
    public void Pack_rejects_string_pool_over_one_million_entries()
    {
        var e = Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(Varint(1_000_001)));
        Assert.Equal("pack: string pool oversized", e.Message);
    }

    [Fact]
    public void Pack_rejects_oversized_narrowed_varints()
    {
        // Span seq 65536 does not fit u16: strict narrowing must refuse, not truncate.
        var span = new List<byte>();
        span.AddRange(Varint(1, 1));
        span.Add((byte)'a');
        span.AddRange(Varint(1)); // one entry
        span.Add(0x00); // flags: no verse, no slice, no text
        span.AddRange(Varint(65536, 0, 0)); // seq 65536, style pool[0], attrs pool[0]
        var e = Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(span.ToArray()));
        Assert.Equal("pack: value 65536 exceeds u16", e.Message);

        // Align block 70000 exceeds u16.
        var align = new List<byte>();
        align.AddRange(Varint(0, 1)); // empty pool, one entry
        align.AddRange(Varint(1, 70000, 2));
        var ea = Assert.Throws<InvalidDataException>(() => PackReader.DecodeAlign(align.ToArray()));
        Assert.Equal("pack: value 70000 exceeds u16", ea.Message);

        // Xref segment 256 exceeds u8.
        var xref = new List<byte>();
        xref.AddRange(Varint(1, 1));
        xref.Add((byte)'a');
        xref.AddRange(Varint(1)); // one entry
        xref.Add(0x00); // flags: no range end
        xref.AddRange(Varint(0, 1, 1, 256, 0)); // book pool[0], ch 1, v 1, segment 256, votes 0
        var ex = Assert.Throws<InvalidDataException>(() => PackReader.DecodeXrefs(xref.ToArray()));
        Assert.Equal("pack: value 256 exceeds u8", ex.Message);

        // Span slice start past u32.
        var slice = new List<byte>();
        slice.AddRange(Varint(1, 1));
        slice.Add((byte)'a');
        slice.AddRange(Varint(1));
        slice.Add(0x02); // flags: slice, no verse, no text
        slice.AddRange(Varint(1, 1, (ulong)uint.MaxValue + 1, 3, 0, 0)); // seq, start, len, style, attrs
        var es = Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(slice.ToArray()));
        Assert.Equal("pack: value " + ((ulong)uint.MaxValue + 1) + " exceeds u32", es.Message);
    }

    [Fact]
    public void Pack_pool_strings_are_normalized_to_nfc()
    {
        var nfd = Encoding.UTF8.GetBytes("e\u0301");
        var blob = new List<byte>();
        blob.AddRange(Varint(1, (ulong)nfd.Length));
        blob.AddRange(nfd);
        blob.AddRange(Varint(1));
        blob.Add(0x00); // flags: no range end
        blob.AddRange(Varint(0, 1, 1, 0, 0)); // target pool[0] 1:1 seg 0, votes 0
        var entry = Assert.Single(PackReader.DecodeXrefs(blob.ToArray()));
        Assert.Equal("\u00e9", entry.ToBook);
    }

    [Fact]
    public void Span_pack_error_taxonomy_is_exact()
    {
        Assert.Equal("pack: truncated blob",
            Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(Array.Empty<byte>())).Message);
        Assert.Equal("pack: varint over 64 bits",
            Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(
                new byte[] { 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x02 })).Message);
        Assert.Equal("pack: string pool oversized",
            Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(Varint(1_000_001))).Message);
        // One pool string of declared length 5 with no bytes behind it.
        Assert.Equal("pack: string beyond blob end",
            Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(new byte[] { 1, 5 })).Message);
        Assert.Equal("pack: string is not UTF-8",
            Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(new byte[] { 1, 1, 0xFF })).Message);
        // Empty pool, 100_001 spans — past the entry-count cap.
        Assert.Equal("pack: entry count oversized",
            Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(Varint(0, 100_001))).Message);
        // One pool string, one span whose style points at pool[9].
        var bad = new List<byte>();
        bad.AddRange(Varint(1, 1));
        bad.Add((byte)'a');
        bad.AddRange(Varint(1));
        bad.Add(0x00); // flags: no verse, no slice, no text
        bad.AddRange(Varint(0, 9));
        Assert.Equal("pack: pool index 9",
            Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(bad.ToArray())).Message);
    }

    [Fact]
    public void Token_pack_wins_over_token_rows_and_corrupt_blob_is_bad_format()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "CREATE TABLE tokens(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, seq INTEGER NOT NULL, surface TEXT NOT NULL DEFAULT '', lemma TEXT NOT NULL DEFAULT '', strong TEXT NOT NULL DEFAULT '', morph TEXT NOT NULL DEFAULT '', gloss TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, verse, seq))");
            Exec(db, "CREATE TABLE token_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id, chapter, verse))");
            Exec(db, "INSERT INTO tokens VALUES(1,1,1,0,'rowword','','','','')");
            Exec(db, "INSERT INTO token_pack VALUES(1,1,1,$blob)", ("$blob", Hex(TokensGoldenHex)));
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasTokens);
            Assert.True(module.HasTokenPack);
            var tokens = module.ReadTokens("GEN", 1);
            // The packed verse wins; the overlapping row rowword never surfaces.
            Assert.Equal(2, tokens.Count);
            Assert.Equal("a", tokens[0].Surface);
            Assert.DoesNotContain(tokens, t => t.Surface == "rowword");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Token_rows_are_the_fallback_when_pack_table_is_empty_or_absent()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "CREATE TABLE tokens(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, seq INTEGER NOT NULL, surface TEXT NOT NULL DEFAULT '', lemma TEXT NOT NULL DEFAULT '', strong TEXT NOT NULL DEFAULT '', morph TEXT NOT NULL DEFAULT '', gloss TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, verse, seq))");
            Exec(db, "CREATE TABLE token_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id, chapter, verse))");
            Exec(db, "INSERT INTO tokens VALUES(1,1,1,0,'rowword','lem','H1','m','g')");
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasTokens);
            Assert.False(module.HasTokenPack); // pack table exists but carries no rows
            var token = Assert.Single(module.ReadTokens("GEN", 1));
            Assert.Equal("rowword", token.Surface);
            Assert.Equal("lem", token.Lemma);
            Assert.Equal("H1", token.Strong);
            Assert.Equal("m", token.Morph);
            Assert.Equal("g", token.Gloss);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_token_surface_is_a_legal_empty_result()
    {
        var path = CreateModule(_ => { });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.False(module.HasTokens);
            Assert.False(module.HasAlignment);
            Assert.Empty(module.ReadTokens("GEN", 1));
            Assert.Empty(module.ReadAlignment("GEN", 1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Corrupt_token_pack_blob_surfaces_as_bad_format()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "CREATE TABLE token_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id, chapter, verse))");
            Exec(db, "INSERT INTO token_pack VALUES(1,1,1,$blob)", ("$blob", new byte[] { 0x80 }));
        });
        try
        {
            using var module = ModuleReader.Open(path);
            var e = Assert.Throws<ModuleException>(() => module.ReadTokens("GEN", 1));
            Assert.Equal(ModuleErrorKind.BadFormat, e.Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Align_pack_wins_over_alignment_rows()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "CREATE TABLE alignment(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, token_seq INTEGER NOT NULL, block INTEGER NOT NULL, span INTEGER NOT NULL, PRIMARY KEY(book_id, chapter, verse, token_seq))");
            Exec(db, "CREATE TABLE align_pack(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL, PRIMARY KEY(book_id, chapter, verse))");
            Exec(db, "INSERT INTO alignment VALUES(1,1,1,7,7,7)");
            Exec(db, "INSERT INTO align_pack VALUES(1,1,1,$blob)", ("$blob", Hex(AlignGoldenHex)));
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasAlignment);
            Assert.True(module.HasAlignPack);
            var entries = module.ReadAlignment("GEN", 1);
            Assert.Equal(2, entries.Count);
            Assert.Equal((ushort)1, entries[0].TokenSeq);
            Assert.Equal((ushort)3, entries[0].Span);
            Assert.DoesNotContain(entries, e => e.TokenSeq == 7);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Alignment_rows_are_the_fallback_when_pack_absent()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "CREATE TABLE alignment(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, token_seq INTEGER NOT NULL, block INTEGER NOT NULL, span INTEGER NOT NULL, PRIMARY KEY(book_id, chapter, verse, token_seq))");
            Exec(db, "INSERT INTO alignment VALUES(1,1,1,4,0,9)");
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasAlignment);
            Assert.False(module.HasAlignPack);
            var entry = Assert.Single(module.ReadAlignment("GEN", 1));
            Assert.Equal((ushort)4, entry.TokenSeq);
            Assert.Equal((ushort)0, entry.Block);
            Assert.Equal((ushort)9, entry.Span);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Opened_module_is_query_only_with_trusted_schema_off()
    {
        var path = CreateModule(_ => { });
        try
        {
            using var module = ModuleReader.Open(path);
            using (var q = module.CreateQuery("PRAGMA query_only"))
            {
                Assert.Equal(1L, Convert.ToInt64(q.ExecuteScalar()));
            }
            using (var q = module.CreateQuery("PRAGMA trusted_schema"))
            {
                Assert.Equal(0L, Convert.ToInt64(q.ExecuteScalar()));
            }
            // Writes are rejected on the defensive read-only connection.
            using (var write = module.CreateQuery("CREATE TABLE evil(x)"))
            {
                Assert.Throws<SqliteException>(() => write.ExecuteNonQuery());
            }
            using (var insert = module.CreateQuery("INSERT INTO meta VALUES('hacked','1')"))
            {
                Assert.Throws<SqliteException>(() => insert.ExecuteNonQuery());
            }
            // Schema formulas are off: load_extension is disabled.
            using (var ext = module.CreateQuery("SELECT load_extension('x')"))
            {
                Assert.Throws<SqliteException>(() => ext.ExecuteScalar());
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_required_table_is_bad_format_not_sqlite_error()
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-test-" + Guid.NewGuid().ToString("N") + ".sb");
        using (var db = new SqliteConnection("Data Source=" + path))
        {
            db.Open();
            Exec(db, "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL)");
            Exec(db, "PRAGMA application_id=1396854065");
        }
        try
        {
            var e = Assert.Throws<ModuleException>(() => ModuleReader.Open(path));
            Assert.Equal(ModuleErrorKind.BadFormat, e.Kind);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string CreateModule(Action<SqliteConnection> fill)
    {
        ModuleReader.EnsureProvider();
        var path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-test-" + Guid.NewGuid().ToString("N") + ".sb");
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
INSERT INTO meta VALUES('format_version','1'),('id','test-module'),('title','Test'),('language','ru'),('direction','ltr'),('versification','rsc'),('name_profile','syn'),('book_order','syn'),('version','1'),('required','pack');
INSERT INTO books VALUES(1,'GEN',1,'Бытие');
");
        fill(db);
        Exec(db, "PRAGMA application_id=" + 0x53424D31);
        return path;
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
}
