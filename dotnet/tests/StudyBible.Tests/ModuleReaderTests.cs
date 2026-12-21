using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

public class ModuleReaderTests
{
    [Fact]
    public void Reads_meta_books_headers_and_merges_packed_spans_by_seq()
    {
        var verse = "e\u0301x"; // NFD bytes: slicing stays byte-exact, NFC happens after decoding.
        var verseBytes = Encoding.UTF8.GetBytes(verse);
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO verses VALUES(1,1,1,$text)", ("$text", verse));
            Exec(db, "INSERT INTO blocks VALUES(1,1,0,'p')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,2,'f',NULL,1,0,NULL,'','q=\"e\"','+','note body')");
            var blob = EncodeSpans(
                new PackedTestSpan(1, 1, 0, 3, "wj", "strong=\"G1\"", string.Empty),
                new PackedTestSpan(3, 1, 3, 1, string.Empty, string.Empty, string.Empty));
            Exec(db, "INSERT INTO span_pack VALUES(1,1,0,$blob)", ("$blob", blob));
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.Equal("test-module", module.Meta.Id);
            Assert.Equal("pack", Assert.Single(module.Meta.Required));
            Assert.True(module.HasSpanPack);
            var book = Assert.Single(module.Books);
            Assert.Equal("GEN", book.Code);
            Assert.Equal("Бытие", book.Title);
            Assert.Equal("Genesis long", module.BookHeader("GEN", "toc1"));
            Assert.Equal("Genesis long", Assert.Single(module.ReadBookHeaders("GEN")).Value);

            var chapter = Assert.IsType<Chapter>(module.ReadChapter("GEN", 1));
            var block = Assert.Single(chapter.Blocks);
            Assert.Equal("p", block.Marker);
            Assert.Equal(4, block.Spans.Count);
            Assert.Equal(new Span.Verse(1), block.Spans[0]);
            var first = Assert.IsType<Span.Text>(block.Spans[1]);
            Assert.Equal("é", first.Content); // e + U+0301 composed only after the UTF-8 byte slice.
            Assert.Equal("wj", first.Style);
            Assert.Equal("strong=\"G1\"", first.Attrs);
            var note = Assert.IsType<Span.Note>(block.Spans[2]);
            Assert.Equal('f', note.KindChar);
            Assert.Equal("+", note.Caller);
            Assert.Equal("note body", note.Content);
            var second = Assert.IsType<Span.Text>(block.Spans[3]);
            Assert.Equal("x", second.Content);
            Assert.Equal("éx", module.ReadRawVerseTexts("GEN", 1)[1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Merges_row_and_packed_spans_with_edge_verse_semantics()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO verses VALUES(1,1,1,'abcdef'),(1,1,2,'XY')");
            Exec(db, "INSERT INTO blocks VALUES(1,1,0,'p'),(1,1,1,'b'),(1,1,2,'p')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,1,'t',NULL,1,0,1,'row','','','')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,2,'f',NULL,1,NULL,NULL,'','q=\"a\" part=\"a\"','+','foot')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,4,'x',NULL,NULL,NULL,NULL,'','q=\"x\" part=\"b\"','-','cross')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,5,'t',NULL,0,NULL,NULL,'','','','zero')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,6,'t',NULL,NULL,NULL,NULL,'','','','loose')");
            Exec(db, "INSERT INTO spans VALUES(1,1,2,1,'v',2,NULL,NULL,NULL,'','','','')");
            Exec(db, "INSERT INTO spans VALUES(1,1,2,2,'t',NULL,NULL,NULL,NULL,'','','','tail')");
            var firstBlock = EncodeSpans(
                new PackedTestSpan(1, 1, 1, 1, "pack", string.Empty, string.Empty),
                new PackedTestSpan(3, 1, 2, 1, "pack", string.Empty, string.Empty));
            Exec(db, "INSERT INTO span_pack VALUES(1,1,0,$blob)", ("$blob", firstBlock));
            var lastBlock = EncodeSpans(new PackedTestSpan(0, 2, 0, 1, "pack", string.Empty, string.Empty));
            Exec(db, "INSERT INTO span_pack VALUES(1,1,2,$blob)", ("$blob", lastBlock));
        });
        try
        {
            using var module = ModuleReader.Open(path);
            var chapter = Assert.IsType<Chapter>(module.ReadChapter("GEN", 1));
            Assert.Equal(3, chapter.Blocks.Count);

            var first = chapter.Blocks[0];
            Assert.Equal(8, first.Spans.Count);
            Assert.Equal(new Span.Verse(1), first.Spans[0]);
            // Duplicate seq=1 proves stable merging: the row span stays before the packed span.
            Assert.Equal(new Span.Text("a", "row", string.Empty), first.Spans[1]);
            Assert.Equal(new Span.Text("b", "pack", string.Empty), first.Spans[2]);
            Assert.Equal(new Span.Note('f', "+", "foot", "q=\"a\" part=\"a\""), first.Spans[3]);
            Assert.Equal(new Span.Text("c", "pack", string.Empty), first.Spans[4]);
            Assert.Equal(new Span.Note('x', "-", "cross", "q=\"x\" part=\"b\""), first.Spans[5]);
            Assert.Equal(new Span.Text("zero", string.Empty, string.Empty), first.Spans[6]);
            Assert.Equal(new Span.Text("loose", string.Empty, string.Empty), first.Spans[7]);

            var empty = chapter.Blocks[1];
            Assert.Equal("b", empty.Marker);
            Assert.Empty(empty.Spans);

            var last = chapter.Blocks[2];
            Assert.Equal(4, last.Spans.Count);
            Assert.Equal(new Span.Verse(2), last.Spans[0]);
            Assert.Equal(new Span.Text("X", "pack", string.Empty), last.Spans[1]);
            // Rust emits explicit v rows verbatim but does not use them to update the synthesized
            // verse-boundary tracker; the repeated Verse(2) pins that exact edge behavior.
            Assert.Equal(new Span.Verse(2), last.Spans[2]);
            Assert.Equal(new Span.Text("tail", string.Empty, string.Empty), last.Spans[3]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Composes_nfd_text_only_after_utf8_byte_slicing()
    {
        // Rust Module::chapter returns the stored UTF-8 unchanged. This divergence is deliberate:
        // the architecture document §5.1 requires NFC normalization at the StudyBible.Data boundary.
        var nfd = "e\u0301x"; // UTF-8 bytes: 65 cc 81 78; the first slice is 3 bytes.
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO verses VALUES(1,1,1,$text)", ("$text", nfd));
            Exec(db, "INSERT INTO blocks VALUES(1,1,0,'p')");
            var blob = EncodeSpans(new PackedTestSpan(1, 1, 0, 3, string.Empty, string.Empty, string.Empty));
            Exec(db, "INSERT INTO span_pack VALUES(1,1,0,$blob)", ("$blob", blob));
            using var stored = db.CreateCommand();
            stored.CommandText = "SELECT text FROM verses WHERE book_id=1 AND chapter=1 AND verse=1";
            Assert.Equal(nfd, stored.ExecuteScalar()); // the database row itself stays NFD.
        });
        try
        {
            using var module = ModuleReader.Open(path);
            var chapter = Assert.IsType<Chapter>(module.ReadChapter("GEN", 1));
            var block = Assert.Single(chapter.Blocks);
            Assert.Equal(new Span.Verse(1), block.Spans[0]);
            var text = Assert.IsType<Span.Text>(block.Spans[1]);
            Assert.Equal("\u00e9", text.Content);
            Assert.True(text.Content.IsNormalized(NormalizationForm.FormC));
            Assert.Equal("\u00e9x", module.ReadRawVerseTexts("GEN", 1)[1]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Rejects_slice_cutting_a_utf8_character()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO verses VALUES(1,1,1,'А')"); // two UTF-8 bytes
            Exec(db, "INSERT INTO blocks VALUES(1,1,0,'p')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,1,'t',NULL,1,1,1,'','','','')");
        }, required: string.Empty);
        try
        {
            using var module = ModuleReader.Open(path);
            var error = Assert.Throws<ModuleException>(() => module.ReadChapter("GEN", 1));
            Assert.Equal(ModuleErrorKind.BadFormat, error.Kind);
            Assert.Contains("outside verse text", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Rejects_unknown_required_feature()
    {
        var path = CreateModule(_ => { }, required: "pack,future-capability");
        try
        {
            var error = Assert.Throws<ModuleException>(() => ModuleReader.Open(path));
            Assert.Equal(ModuleErrorKind.UnsupportedFeature, error.Kind);
            Assert.Contains("future-capability", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Rejects_wrong_application_id()
    {
        var path = CreateModule(_ => { }, applicationId: 0);
        try
        {
            var error = Assert.Throws<ModuleException>(() => ModuleReader.Open(path));
            Assert.Equal(ModuleErrorKind.BadFormat, error.Kind);
            Assert.Contains("application_id", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Canonical_dump_orders_meta_keys_by_utf8_bytes()
    {
        var bmp = "\uE000";       // UTF-8: EE 80 80
        var astral = "\U00010000"; // UTF-8: F0 90 80 80, but UTF-16 starts with U+D800.
        Assert.True(string.CompareOrdinal(astral, bmp) < 0); // UTF-16 ordinal reverses this pair.
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO meta VALUES($key,'bmp')", ("$key", bmp));
            Exec(db, "INSERT INTO meta VALUES($key,'astral')", ("$key", astral));
            Exec(db, "INSERT INTO verses VALUES(1,1,1,'x')");
            Exec(db, "INSERT INTO blocks VALUES(1,1,0,'p')");
            Exec(db, "INSERT INTO spans VALUES(1,1,0,1,'t',NULL,NULL,NULL,NULL,'','','','x')");
            using var ordered = db.CreateCommand();
            ordered.CommandText = "SELECT key FROM meta WHERE key IN ($bmp,$astral) ORDER BY key";
            ordered.Parameters.AddWithValue("$bmp", bmp);
            ordered.Parameters.AddWithValue("$astral", astral);
            using var reader = ordered.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(bmp, reader.GetString(0)); // SQLite BINARY collation is UTF-8 byte order.
            Assert.True(reader.Read());
            Assert.Equal(astral, reader.GetString(0));
            Assert.False(reader.Read());
        }, required: string.Empty);
        try
        {
            using var module = ModuleReader.Open(path);
            var dump = CanonicalDump.Chapter(module, "GEN", 1);
            var bmpPos = dump.IndexOf("meta \"" + bmp + "\"", StringComparison.Ordinal);
            var astralPos = dump.IndexOf("meta \"" + astral + "\"", StringComparison.Ordinal);
            Assert.True(bmpPos >= 0);
            Assert.True(astralPos >= 0);
            Assert.True(bmpPos < astralPos, "canonical meta order must be UTF-8 byte order, not UTF-16 ordinal");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Chapters_lists_the_chapters_the_module_carries_and_nothing_else()
    {
        var path = CreateModule(db =>
        {
            Exec(db, "INSERT INTO books VALUES(2,'EXO',2,'Исход')");
            Exec(db, "INSERT INTO verses VALUES(1,1,1,'a'),(1,3,1,'c'),(2,1,1,'x')");
            Exec(db, "INSERT INTO blocks VALUES(1,1,0,'p'),(1,3,0,'p')");
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasChapterListing);
            Assert.Equal(new ushort[] { 1, 3 }, module.Chapters("GEN"));
            // EXO is a book of the module but carries no blocks: no chapters, and ReadChapter
            // rejects them too, so the listing and the reading flow agree.
            Assert.Empty(module.Chapters("EXO"));
            Assert.Null(module.ReadChapter("EXO", 1));
            Assert.Null(module.ReadChapter("GEN", 2));
            Assert.Empty(module.Chapters("XXX"));
            Assert.Empty(module.Chapters(string.Empty));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_module_without_blocks_reports_no_chapter_listing()
    {
        var path = CreateModule(db => Exec(db, "INSERT INTO verses VALUES(1,1,1,'a')"));
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.False(module.HasChapterListing);
            Assert.Empty(module.Chapters("GEN"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Pack_decoder_rejects_non_utf8_pool_string()
    {
        var blob = new byte[] { 1, 1, 0xff, 0 };
        Assert.Throws<InvalidDataException>(() => PackReader.DecodeSpans(blob));
    }

    [Fact]
    public void Token_and_alignment_reads_take_a_verse_range_and_the_listing_is_cheap()
    {
        var path = CreateModule(db =>
        {
            Exec(db, @"
CREATE TABLE tokens(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, seq INTEGER NOT NULL, surface TEXT NOT NULL DEFAULT '', lemma TEXT NOT NULL DEFAULT '', strong TEXT NOT NULL DEFAULT '', morph TEXT NOT NULL DEFAULT '', gloss TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, verse, seq));
CREATE TABLE alignment(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, token_seq INTEGER NOT NULL, block INTEGER NOT NULL, span INTEGER NOT NULL, PRIMARY KEY(book_id, chapter, verse, token_seq));
INSERT INTO tokens VALUES(1,1,1,0,'א','d/1980','','',''),(1,1,1,1,'ב','1177+','','',''),(1,1,3,0,'ג','b','','',''),(1,1,7,0,'ד','3068','H3068','Ncmsa','');
INSERT INTO alignment VALUES(1,1,1,0,0,1),(1,1,1,1,0,2),(1,1,3,0,0,3),(1,1,7,0,0,4);
INSERT INTO tokens VALUES(1,2,1,0,'ה','l','','','');
");
        });
        try
        {
            using var module = ModuleReader.Open(path);
            Assert.True(module.HasTokens);
            Assert.True(module.HasAlignment);

            // the listing is the verse numbers alone, ascending: 1, 3 and 7 of chapter 1
            Assert.Equal(new ushort[] { 1, 3, 7 }, module.ReadTokenVerses("GEN", 1));
            Assert.Equal(new ushort[] { 1 }, module.ReadTokenVerses("GEN", 2));
            Assert.Empty(module.ReadTokenVerses("GEN", 3));
            Assert.Empty(module.ReadTokenVerses("MRK", 1));

            // a verse range reads exactly those verses, in the order of the whole-chapter read
            var whole = module.ReadTokens("GEN", 1);
            Assert.Equal(4, whole.Count);
            var one = module.ReadTokens("GEN", 1, 1, null);
            Assert.Equal(new[] { 1, 1 }, one.Select(t => (int)t.Verse));
            Assert.Equal(whole.Take(2), one);
            var window = module.ReadTokens("GEN", 1, 1, 3);
            Assert.Equal(whole.Take(3), window);
            Assert.Equal(whole.Skip(3), module.ReadTokens("GEN", 1, 4, 7));
            Assert.Empty(module.ReadTokens("GEN", 1, 4, 6));
            Assert.Empty(module.ReadAlignment("GEN", 1, 4, 6));

            // the alignment filter follows the same rule as the token filter
            var wholeAlignment = module.ReadAlignment("GEN", 1);
            Assert.Equal(wholeAlignment.Take(3), module.ReadAlignment("GEN", 1, 1, 3));
            Assert.Equal(wholeAlignment.Skip(2).Take(1), module.ReadAlignment("GEN", 1, 3, null));

            // the Strong code a reader reports: the stored strong column wins, otherwise the
            // number at the end of the lemma behind its morphology prefix chain
            Assert.Equal("1980", whole[0].EffectiveStrong);
            Assert.Equal("1177", whole[1].EffectiveStrong);
            Assert.Equal(string.Empty, whole[2].EffectiveStrong);
            Assert.Equal("H3068", whole[3].EffectiveStrong);
            Assert.Equal("3068", whole[3].Lemma, StringComparer.Ordinal);
            Assert.Equal(string.Empty, ModuleToken.StrongNumberOf("l"));
            Assert.Equal(string.Empty, ModuleToken.StrongNumberOf(string.Empty));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed record PackedTestSpan(ushort Seq, ushort? Verse, uint? Start, uint? Len, string Style, string Attrs, string Text);

    private static string CreateModule(Action<SqliteConnection> fill, string required = "pack", long applicationId = 0x53424D31)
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
INSERT INTO meta VALUES('format_version','1'),('id','test-module'),('title','Test'),('language','ru'),('direction','ltr'),('versification','rsc'),('name_profile','syn'),('book_order','syn'),('version','1'),('required',$required);
INSERT INTO books VALUES(1,'GEN',1,'Бытие');
INSERT INTO book_headers VALUES(1,'toc1','Genesis long');
", ("$required", required));
        fill(db);
        Exec(db, "PRAGMA application_id=" + applicationId.ToString(System.Globalization.CultureInfo.InvariantCulture));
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

    private static byte[] EncodeSpans(params PackedTestSpan[] entries)
    {
        var pool = new List<string>();
        var indexes = new Dictionary<string, uint>(StringComparer.Ordinal);
        uint Index(string s)
        {
            if (indexes.TryGetValue(s, out var existing))
            {
                return existing;
            }
            var index = (uint)pool.Count;
            pool.Add(s);
            indexes[s] = index;
            return index;
        }
        foreach (var entry in entries)
        {
            Index(entry.Style);
            Index(entry.Attrs);
            Index(entry.Text);
        }
        var output = new MemoryStream();
        void Varint(ulong value)
        {
            while (true)
            {
                var b = (byte)(value & 0x7f);
                value >>= 7;
                if (value == 0)
                {
                    output.WriteByte(b);
                    return;
                }
                output.WriteByte((byte)(b | 0x80));
            }
        }
        Varint((ulong)pool.Count);
        foreach (var s in pool)
        {
            var bytes = Encoding.UTF8.GetBytes(s);
            Varint((ulong)bytes.Length);
            output.Write(bytes, 0, bytes.Length);
        }
        Varint((ulong)entries.Length);
        foreach (var entry in entries)
        {
            byte flags = 0;
            if (entry.Verse is not null) flags |= 1;
            if (entry.Start is not null && entry.Len is not null) flags |= 2;
            if (entry.Text.Length != 0) flags |= 4;
            output.WriteByte(flags);
            Varint(entry.Seq);
            if (entry.Verse is ushort verse) Varint(verse);
            if (entry.Start is uint start && entry.Len is uint len)
            {
                Varint(start);
                Varint(len);
            }
            Varint(Index(entry.Style));
            Varint(Index(entry.Attrs));
            if ((flags & 4) != 0) Varint(Index(entry.Text));
        }
        return output.ToArray();
    }
}
