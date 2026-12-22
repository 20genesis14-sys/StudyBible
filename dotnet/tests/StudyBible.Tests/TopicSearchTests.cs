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
/// Topical (semantic) search engine tests: binary codecs, a synthetic semantic-vec
/// module with hand-computed ranking expectations, and the oracle-parity probes of
/// apps/studybible-flutter/rust/src/api/semantic.rs:1591-1759 against live data.
/// Live tests no-op without STUDYBIBLE_DATA, exactly like the oracle's open_idx().
/// </summary>
public sealed class TopicSearchTests
{
    // ---------- binary codecs (semantic.rs:35-112) ----------

    [Fact]
    public void DecodePairsDeltaVarint()
    {
        // postings (5, w=200), (5+130=135, w=1): deltas 5, 130 — 130 is two LEB128 bytes 0x82 0x01
        var blob = new byte[] { 5, 200, 0x82, 0x01, 1 };
        var pairs = TopicBlob.DecodePairs(blob);
        Assert.Equal(new List<(long, long)> { (5, 200), (135, 1) }, pairs);
        Assert.Empty(TopicBlob.DecodePairs(Array.Empty<byte>()));
    }

    [Fact]
    public void DequantScaleAndLanes()
    {
        // scale 1.27 → 1.27/127 = 0.01 per int8 lane unit
        var blob = new byte[4 + 2];
        BitConverter.GetBytes(1.27f).CopyTo(blob, 0);
        blob[4] = unchecked((byte)(sbyte)100);
        blob[5] = unchecked((byte)(sbyte)-50);
        var v = TopicBlob.Dequant(blob, 2)!;
        Assert.Equal(1.0f, v[0], 5);
        Assert.Equal(-0.5f, v[1], 5);
        Assert.Null(TopicBlob.Dequant(new byte[3], 2));
    }

    [Fact]
    public void CosineIsDotOfNormedVectors()
    {
        Assert.Equal(1.0f, TopicBlob.Cosine(new float[] { 1, 0 }, new float[] { 1, 0 }), 5);
        Assert.Equal(0.0f, TopicBlob.Cosine(new float[] { 1, 0 }, new float[] { 0, 1 }), 5);
    }

    // ---------- norm (semantic.rs:64-78) ----------

    [Theory]
    [InlineData("Verses about forgiveness!", "verses about forgiveness")]
    [InlineData("  гнев,  и; гнев  ", "гнев и гнев")]
    [InlineData("!!!", "")]
    public void NormCollapsesNonAlnum(string input, string expected)
    {
        Assert.Equal(expected, TopicRanker.Norm(input));
    }

    [Theory]
    [InlineData("the", true)]
    [InlineData("you", true)]
    [InlineData("words", true)]
    [InlineData("не", true)]
    [InlineData("что", true)]
    [InlineData("forgiveness", false)]
    [InlineData("гнев", false)]
    [InlineData("word", false)]
    public void IsFnLists(string word, bool expected)
    {
        Assert.Equal(expected, TopicRanker.IsFn(word));
    }

    // ---------- synthetic semantic-vec module ----------

    private static byte[] EncodeVec(float scale, params sbyte[] lanes)
    {
        var blob = new byte[4 + lanes.Length];
        BitConverter.GetBytes(scale).CopyTo(blob, 0);
        for (var i = 0; i < lanes.Length; i++)
        {
            blob[4 + i] = unchecked((byte)lanes[i]);
        }
        return blob;
    }

    /// <summary>Unit vector in one lane, quantized exactly: scale 127/lane → lane 127*0.01*100/127 hmm — use scale 1.27, lane 100 → 1.0.</summary>
    private static byte[] UnitVec(int dim, int lane)
    {
        var lanes = new sbyte[dim];
        lanes[lane] = 100;
        return EncodeVec(1.27f, lanes);
    }

    private static byte[] EncodePostings(params (long Id, int Weight)[] entries)
    {
        var bytes = new List<byte>();
        long prev = 0;
        foreach (var (id, w) in entries)
        {
            var delta = (ulong)(id - prev);
            prev = id;
            while (delta >= 0x80)
            {
                bytes.Add((byte)(delta & 0x7F | 0x80));
                delta >>= 7;
            }
            bytes.Add((byte)delta);
            bytes.Add((byte)w);
        }
        return bytes.ToArray();
    }

    private static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] ps)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in ps)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Minimal semantic-vec module, dim=2:
    /// term peace vid1 (sif 100) vec [1,0]; term love vid2 (sif 200) vec [0,1];
    /// verses vno1 GEN.1.1 vec [1,0], vno2 GEN.1.2 vec [0,1], vno3 GEN.1.3 vec [1,0];
    /// post_sem vid1 → [(1,255),(3,128)]; post_topic vid1 → [(1,255),(2,64)];
    /// post_xref vid1 → [(2,255)]; expand_sem vid1 → [(2,200)]; neighbor vid2 post_topic [(3,200)], post_sem [(2,255)].
    /// </summary>
    private static string CreateSemanticModule(out string dir)
    {
        ModuleReader.EnsureProvider();
        dir = AwAuiTestData.NewTempDir();
        var modules = Path.Combine(dir, "modules");
        Directory.CreateDirectory(modules);
        var path = Path.Combine(modules, "semantic-vec.sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
CREATE TABLE off_verse(verse_no INTEGER PRIMARY KEY, book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL);
CREATE TABLE vec_verse(vid INTEGER PRIMARY KEY, book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE vec_term(vid INTEGER PRIMARY KEY, term TEXT NOT NULL, lang TEXT NOT NULL DEFAULT 'en', source TEXT NOT NULL DEFAULT '', blob BLOB NOT NULL);
CREATE TABLE vec_tmpl(vid INTEGER PRIMARY KEY, pattern TEXT NOT NULL, lang TEXT NOT NULL DEFAULT 'en', blob BLOB NOT NULL);
CREATE TABLE sif_w(term_vid INTEGER PRIMARY KEY, w INTEGER NOT NULL);
CREATE TABLE term_norm(norm TEXT PRIMARY KEY, vid INTEGER NOT NULL);
CREATE TABLE term_stem(stem TEXT NOT NULL, prio INTEGER NOT NULL, vid INTEGER NOT NULL);
CREATE TABLE term_alias(norm TEXT PRIMARY KEY, terms TEXT NOT NULL);
CREATE TABLE tmpl_match(vid INTEGER PRIMARY KEY, prefix TEXT NOT NULL, suffix TEXT NOT NULL, lang TEXT NOT NULL DEFAULT 'en');
CREATE TABLE post_sem(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE post_topic(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE post_xref(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
CREATE TABLE expand_sem(term_vid INTEGER PRIMARY KEY, n INTEGER NOT NULL, blob BLOB NOT NULL);
INSERT INTO meta VALUES('format_version','1'),('id','semantic-vec'),('title','sem'),('language','en'),('direction','ltr'),('versification','eng'),('name_profile','en'),('book_order','syn'),('version','1'),('required',''),('semantic_dim','2');
INSERT INTO books VALUES(1,'GEN',1,'Genesis');
INSERT INTO off_verse VALUES(1,1,1,1),(2,1,1,2),(3,1,1,3);
");
        Exec(db, "INSERT INTO vec_verse VALUES(1,1,1,1,$b)", ("$b", UnitVec(2, 0)));
        Exec(db, "INSERT INTO vec_verse VALUES(2,1,1,2,$b)", ("$b", UnitVec(2, 1)));
        Exec(db, "INSERT INTO vec_verse VALUES(3,1,1,3,$b)", ("$b", UnitVec(2, 0)));
        Exec(db, "INSERT INTO vec_term VALUES(1,'peace','en','',$b)", ("$b", UnitVec(2, 0)));
        Exec(db, "INSERT INTO vec_term VALUES(2,'love','en','',$b)", ("$b", UnitVec(2, 1)));
        Exec(db, "INSERT INTO sif_w VALUES(1,100),(2,200)");
        Exec(db, "INSERT INTO term_norm VALUES('peace',1),('love',2)");
        Exec(db, "INSERT INTO term_stem VALUES('peac',0,1),('love',0,2)");
        Exec(db, "INSERT INTO post_sem VALUES(1,2,$b)", ("$b", EncodePostings((1, 255), (3, 128))));
        Exec(db, "INSERT INTO post_topic VALUES(1,2,$b)", ("$b", EncodePostings((1, 255), (2, 64))));
        Exec(db, "INSERT INTO post_xref VALUES(1,1,$b)", ("$b", EncodePostings((2, 255))));
        Exec(db, "INSERT INTO expand_sem VALUES(1,1,$b)", ("$b", EncodePostings((2, 200))));
        Exec(db, "INSERT INTO post_sem VALUES(2,1,$b)", ("$b", EncodePostings((2, 255))));
        Exec(db, "INSERT INTO post_topic VALUES(2,1,$b)", ("$b", EncodePostings((3, 200))));
        Exec(db, "INSERT INTO vec_tmpl VALUES(1,'what about x','en',$b)", ("$b", UnitVec(2, 1)));
        Exec(db, "INSERT INTO tmpl_match VALUES(1,'what about ','','en')");
        Exec(db, "INSERT INTO term_alias VALUES('shalom','peace')");
        Exec(db, "PRAGMA application_id=1396854065"); // 0x53424D31
        return path;
    }

    /// <summary>Translation module (eng) with verse texts, beside the semantic module.</summary>
    private static string CreateTranslationModule(string dir)
    {
        var path = Path.Combine(dir, "modules", "engtest.sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
INSERT INTO meta VALUES('format_version','1'),('id','engtest'),('title','T'),('language','en'),('direction','ltr'),('versification','eng'),('name_profile','en'),('book_order','syn'),('version','1'),('required',''),('content_hash','synthhash');
INSERT INTO books VALUES(1,'GEN',1,'Genesis');
INSERT INTO verses VALUES(1,1,1,'Peace be still.'),(1,1,2,'And love one another.'),(1,1,3,'The peace of God passes understanding.');
");
        Exec(db, "PRAGMA application_id=1396854065");
        return path;
    }

    [Fact]
    public void MatchTermsExactWeightAndSif()
    {
        var path = CreateSemanticModule(out _);
        using var idx = new TopicIndexReader(ModuleReader.Open(path));
        var matches = TopicRanker.MatchTerms(idx, "peace");
        var term = Assert.Single(matches.Terms);
        // weight = (sif 100 + 1) × pos_w 1.0 (semantic.rs:372)
        Assert.Equal(1, term.Vid);
        Assert.Equal(101.0f, term.Weight, 4);
        Assert.True(matches.ContentAnchor);
    }

    [Fact]
    public void MatchTermsAliasExpansionThroughRanked()
    {
        var path = CreateSemanticModule(out _);
        using var idx = new TopicIndexReader(ModuleReader.Open(path));
        var expanded = TopicRanker.ExpandAliases(idx, "shalom");
        Assert.Equal("shalom peace", expanded);
    }

    [Fact]
    public void QueryVectorSifAverageAndL2()
    {
        var path = CreateSemanticModule(out _);
        using var idx = new TopicIndexReader(ModuleReader.Open(path));
        var matches = TopicRanker.MatchTerms(idx, "peace love");
        // weights: peace (100+1)*1.0 = 101 in lane0; love (200+1)*0.75 = 150.75 in lane1
        var qv = TopicRanker.QueryVector(idx, 2, matches)!;
        var w0 = 101.0f;
        var w1 = 150.75f;
        var total = w0 + w1;
        var x = w0 / total;
        var y = w1 / total;
        var n = MathF.Sqrt(x * x + y * y);
        Assert.Equal(x / n, qv[0], 4);
        Assert.Equal(y / n, qv[1], 4);
    }

    [Fact]
    public void RankedHitsFollowTheFusedFormula()
    {
        var path = CreateSemanticModule(out var dir);
        var tmPath = CreateTranslationModule(dir);
        using var idx = new TopicIndexReader(ModuleReader.Open(path));
        using var tm = ModuleReader.Open(tmPath);
        var hits = TopicRanker.SearchRanked(idx, tm, tmPath, "peace");
        Assert.NotEmpty(hits);
        // vno1 must dominate: vec [1,0] = exact query direction, strongest post_sem and post_topic
        Assert.Equal(1, hits[0].Vno);
        Assert.Equal(1, hits[0].BookId);
        // sanity of the fused composition for vno1: d=1 → 0.2*(0.5+0.5)=0.2; a=1 → 0.1; t=1 → 0.45; x=0;
        // fts varies with the sidecar, but the total must stay under 0.2+0.1+0.2+0.45+0.05=1.0 (+pericope)
        Assert.InRange(hits[0].Score, 0.7, 1.1);
        Assert.True(hits[0].Score > hits[^1].Score || hits.Count == 1, "sorted by score descending");
    }

    [Fact]
    public void EmptyResultThresholdBlocksGarbage()
    {
        var path = CreateSemanticModule(out var dir);
        var tmPath = CreateTranslationModule(dir);
        using var idx = new TopicIndexReader(ModuleReader.Open(path));
        using var tm = ModuleReader.Open(tmPath);
        Assert.Empty(TopicRanker.SearchRanked(idx, tm, tmPath, "zzzqqq blargh"));
        Assert.Empty(TopicRanker.SearchRanked(idx, tm, tmPath, ""));
    }

    [Fact]
    public void TemplateMatchFeedsVectorAndAnchor()
    {
        var path = CreateSemanticModule(out _);
        using var idx = new TopicIndexReader(ModuleReader.Open(path));
        var matches = TopicRanker.MatchTerms(idx, "what about peace");
        Assert.Single(matches.Tmpl);
        // the slot "peace" joins the terms through the template rule
        Assert.Contains(matches.Terms, t => t.Vid == 1);
    }

    [Fact]
    public void EngineEndToEndOnSyntheticModules()
    {
        CreateSemanticModule(out var dir);
        var tmPath = CreateTranslationModule(dir);
        using var engine = TopicSearchEngine.Open(tmPath, dir);
        Assert.NotNull(engine);
        Assert.True(engine!.HasIndex);
        var hits = engine.Search("peace", 50);
        Assert.NotEmpty(hits);
        Assert.Equal("GEN", hits[0].Book);
        Assert.Equal((ushort)1, hits[0].Chapter);
        Assert.False(string.IsNullOrEmpty(hits[0].Snippet), "snippet is the translation verse text");
        // limit clamp 1..500 (semantic.rs:1217)
        Assert.Single(engine.Search("peace", 1));
    }

    // ---------- live oracle parity (semantic.rs:1591-1759), no-op without STUDYBIBLE_DATA ----------

    private static string? LiveTranslation()
    {
        var data = AwAuiTestData.DataDirectory();
        if (data == null)
        {
            return null;
        }
        var p = Path.Combine(data, "modules", "engbsb.sbz");
        return File.Exists(p) ? p : null;
    }

    [Fact]
    public void OracleEmptyStateAnchor()
    {
        var tmPath = LiveTranslation();
        if (tmPath == null)
        {
            return; // no-op without STUDYBIBLE_DATA, like the oracle's open_idx
        }
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        Assert.NotNull(engine);
        foreach (var q in new[]
        {
            "qwfp zxcvbnm", "фывапро лджэуыв олврп", "zzzqqq blargh", "the qwfp zxcvbnm",
            "you qwfp zxcvbnm", "we zzzqqq", "the", "you",
        })
        {
            Assert.Empty(engine!.Search(q, 50));
        }
        foreach (var q in new[]
        {
            "гнев", "молитва", "завет", "wisdom", "sabbath", "прощение грехов", "молимся",
            "смиряться", "тревожусь", "anxiety over tomorrow", "comfort after death in the family",
            "о чём не стоит тревожиться", "loyal friend", "pride and humility", "слова", "words", "слова о вере",
        })
        {
            Assert.NotEmpty(engine!.Search(q, 50));
        }
    }

    [Fact]
    public void OracleProbeTopHitsAreSane()
    {
        var tmPath = LiveTranslation();
        if (tmPath == null)
        {
            return;
        }
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        // oracle semantic_probe expects topical hits with Matthew 6 in the lead for the anxiety theme
        var hits = engine!.Search("anxiety over tomorrow", 50);
        Assert.NotEmpty(hits);
        Assert.Contains(hits.Take(10), h => h.Book == "MAT" && h.Chapter == 6);
    }

    /// <summary>
    /// Gate B quality smoke on live data: the frozen 70-query rubric of
    /// tools/strongs/semantic/eval_user_queries_gateb.json. The oracle reference point is
    /// hit@5 ≈ 0.30 (frozen gate B); this port measures ≈ 0.46 with engbsb, the assertion
    /// keeps a wide margin as a regression tripwire, not a quality gate (OQ 68 owns quality).
    /// </summary>
    [Fact]
    public void GateBHitAt5RegressionTripwire()
    {
        var tmPath = LiveTranslation();
        if (tmPath == null)
        {
            return;
        }
        using var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir());
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream("StudyBible.Tests.eval_user_queries_gateb.json")!;
        using var doc = System.Text.Json.JsonDocument.Parse(s);
        var osisToCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in BookCatalog.Builtin.Books)
        {
            osisToCode[b.Osis] = b.Code.ToString();
        }
        var n = 0;
        var hit5 = 0;
        foreach (var q in doc.RootElement.GetProperty("queries").EnumerateArray())
        {
            var query = q.GetProperty("query").GetString()!;
            var expected = q.GetProperty("expected_passages").EnumerateArray()
                .Where(e => e.GetProperty("relevance").GetInt32() == 2)
                .Select(e => e.GetProperty("osis").GetString()!)
                .ToList();
            var hits = engine!.Search(query, 50);
            n++;
            var hit = false;
            foreach (var osis in expected)
            {
                var parts = osis.Split('.');
                if (parts.Length < 3 || !osisToCode.TryGetValue(parts[0], out var code)
                    || !int.TryParse(parts[1], out var ech) || !int.TryParse(parts[2], out var evs))
                {
                    continue;
                }
                if (hits.Take(5).Any(h => h.Book == code && h.Chapter == ech && h.Verse == evs))
                {
                    hit = true;
                    break;
                }
            }
            if (hit)
            {
                hit5++;
            }
        }
        Assert.True(n == 70, "frozen gate B has exactly 70 queries, got " + n);
        Assert.True((double)hit5 / n >= 0.25, $"hit@5 regression: {hit5}/{n}");
    }

    // ---------- review round 1: N1 ownership, N2 corrupt semantic_dim ----------

    private static SqliteConnection ConnectionOf(TopicSearchEngine engine)
    {
        var translation = typeof(TopicSearchEngine)
            .GetField("_translation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(engine)!;
        return (SqliteConnection)typeof(ModuleReader)
            .GetField("_connection", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(translation)!;
    }

    [Fact]
    public void OpenPathDisposeClosesTheTranslationConnection()
    {
        CreateSemanticModule(out var dir);
        var tmPath = CreateTranslationModule(dir);
        var engine = TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir())!;
        Assert.NotEmpty(engine.Search("peace", 5));
        var connection = ConnectionOf(engine);
        Assert.Equal(System.Data.ConnectionState.Open, connection.State);
        engine.Dispose();
        // Pooling is off, so a leaked reader would keep the connection open (review N1).
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void CtorPathLeavesTheCallerOwnedReaderOpen()
    {
        CreateSemanticModule(out var dir);
        var tmPath = CreateTranslationModule(dir);
        using var reader = ModuleReader.Open(tmPath);
        var engine = new TopicSearchEngine(reader, tmPath, null);
        engine.Dispose();
        // The caller-owned reader survives the engine Dispose and still queries.
        Assert.NotEmpty(reader.Books);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("junk")]
    public void CorruptSemanticDimFallsBackTo256(string bad)
    {
        var path = CreateSemanticModule(out _);
        using (var db = new SqliteConnection("Data Source=" + path))
        {
            db.Open();
            Exec(db, "UPDATE meta SET value=$v WHERE key='semantic_dim'", ("$v", bad));
        }
        using var idx = new TopicIndexReader(ModuleReader.Open(path));
        // The oracle parses usize: negative or non-numeric fails the parse and falls
        // back to 256 (semantic.rs:1357-1364) — no OverflowException at query time.
        Assert.Equal(256, idx.VectorDim());
    }

    // ---------- review round 2: missing sif_w / vec_term / vec_tmpl degrade like the oracle ----------

    private static void DropTable(string modulePath, string table)
    {
        using var db = new SqliteConnection("Data Source=" + modulePath);
        db.Open();
        Exec(db, "DROP TABLE " + table);
    }

    private static TopicSearchEngine OpenSynthetic(string dir)
    {
        var tmPath = CreateTranslationModule(dir);
        return TopicSearchEngine.Open(tmPath, AwAuiTestData.NewTempDir())!;
    }

    [Fact]
    public void MissingSifTableDefaultsWeightsTo200()
    {
        CreateSemanticModule(out var dir);
        var semPath = Path.Combine(dir, "modules", "semantic-vec.sb");
        DropTable(semPath, "sif_w");
        // Weight pin: the default (200+1) must actually engage — the intact module scores
        // 101.0 for "peace" (pinned in MatchTermsExactWeightAndSif). A fused-score assertion
        // cannot prove this for a single-token query: the channel normalizations (a/a_max,
        // t/t_max, x/x_max, L2 of qv) cancel the uniform weight scale exactly, so the intact
        // and the degraded module produce identical top scores (measured 0.9900 both).
        using var idx = new TopicIndexReader(ModuleReader.Open(semPath), owns: true);
        var term = Assert.Single(TopicRanker.MatchTerms(idx, "peace").Terms);
        Assert.Equal(201.0f, term.Weight, 4);
        // The search itself must not throw and still ranks through the other channels.
        using var engine = OpenSynthetic(dir);
        var hits = engine.Search("peace", 5);
        Assert.NotEmpty(hits);
    }

    [Fact]
    public void MissingVecTermTableDisablesDenseChannelButSearchContinues()
    {
        CreateSemanticModule(out var dir);
        DropTable(Path.Combine(dir, "modules", "semantic-vec.sb"), "vec_term");
        using var engine = OpenSynthetic(dir);
        // prepare(...).ok()? in the oracle drops the whole query vector; the A/FTS/T/X
        // channels still rank verses (semantic.rs:958-960). Must not throw, must still hit.
        var hits = engine.Search("peace", 5);
        Assert.NotEmpty(hits);
    }

    [Fact]
    public void MissingVecTmplTableDoesNotThrow()
    {
        CreateSemanticModule(out var dir);
        var semPath = Path.Combine(dir, "modules", "semantic-vec.sb");
        // Setup proof: the query must actually exercise vec_tmpl — "what about peace"
        // matches the "what about " template (slot "peace"), so matches.Tmpl is non-empty
        // and an intact module builds a query vector. A bare "peace" query never touches
        // vec_tmpl at all (review round 3 finding: the pin was vacuous).
        using (var intact = new TopicIndexReader(ModuleReader.Open(semPath), owns: true))
        {
            var matches = TopicRanker.MatchTerms(intact, "what about peace");
            Assert.NotEmpty(matches.Tmpl);
            Assert.NotNull(TopicRanker.QueryVector(intact, 2, matches));
        }
        DropTable(semPath, "vec_tmpl");
        using var engine = OpenSynthetic(dir);
        var hits = engine.Search("what about peace", 5);
        Assert.NotEmpty(hits);
    }

    [Fact]
    public void MissingVecTmplDisablesTheWholeDenseChannelEvenWithTermHits()
    {
        CreateSemanticModule(out var dir);
        var semPath = Path.Combine(dir, "modules", "semantic-vec.sb");
        DropTable(semPath, "vec_tmpl");
        using var idx = new TopicIndexReader(ModuleReader.Open(semPath), owns: true);
        // Oracle: prepare(...).ok()? for BOTH vec tables upfront — vec_tmpl missing drops
        // the entire query vector even though vec_term is intact and a term matched
        // (semantic.rs:958-960, 971-973). Cross-case of review round 3.
        var matches = TopicRanker.MatchTerms(idx, "peace");
        Assert.NotEmpty(matches.Terms);
        Assert.Null(TopicRanker.QueryVector(idx, 2, matches));
    }

    [Fact]
    public void MissingVecTermDisablesTheWholeDenseChannelEvenWithTemplateHits()
    {
        CreateSemanticModule(out var dir);
        var semPath = Path.Combine(dir, "modules", "semantic-vec.sb");
        DropTable(semPath, "vec_term");
        using var idx = new TopicIndexReader(ModuleReader.Open(semPath), owns: true);
        var matches = TopicRanker.MatchTerms(idx, "what about peace");
        Assert.NotEmpty(matches.Tmpl);
        Assert.Null(TopicRanker.QueryVector(idx, 2, matches));
    }

    [Fact]
    public void IntactVecTablesBuildTheQueryVector()
    {
        CreateSemanticModule(out var dir);
        var semPath = Path.Combine(dir, "modules", "semantic-vec.sb");
        using var idx = new TopicIndexReader(ModuleReader.Open(semPath), owns: true);
        // Control for the cross-cases: same matches, intact tables -> dense channel on.
        var matches = TopicRanker.MatchTerms(idx, "what about peace");
        Assert.NotNull(TopicRanker.QueryVector(idx, 2, matches));
    }

    // ---------- review round 4: foreign-typed vec_verse rows skip like the oracle ----------

    private static void ExecSql(string dbPath, string sql)
    {
        using var db = new SqliteConnection("Data Source=" + dbPath);
        db.Open();
        Exec(db, sql);
    }

    [Fact]
    public void TextInVecVerseBlobSkipsTheRowInsteadOfThrowing()
    {
        CreateSemanticModule(out var dir);
        var semPath = Path.Combine(dir, "modules", "semantic-vec.sb");
        // Oracle: the per-candidate row read is query_row(...).ok() — a column type error
        // is None -> continue, never an error out of the search (semantic.rs:1447-1462).
        ExecSql(semPath, "UPDATE vec_verse SET blob='junk' WHERE vid=1");
        using var engine = OpenSynthetic(dir);
        var hits = engine.Search("peace", 5);
        // vid1 is corrupt and skipped; the second posting of "peace" (vno3) still hits.
        Assert.Contains(hits, h => h.Chapter == 1 && h.Verse == 3);
        Assert.DoesNotContain(hits, h => h.Chapter == 1 && h.Verse == 1);
    }
}

