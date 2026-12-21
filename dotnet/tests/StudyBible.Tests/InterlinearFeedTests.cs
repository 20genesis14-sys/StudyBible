// Interlinear feed over the real modules (Stage 3 M6): tokens and alignment of one
// chapter, the verse grouping, laziness and the one-chapter-read invariant.
// Data check, not a replay of the code: Hebrew oshb.sb (PSA 119, niqqud, 176 verses) and
// Greek ugnt.sb (JHN 1, Strong + morphology), translation taken from engbsb.sb.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StudyBible.App;
using StudyBible.App.Interlinear;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;
using Xunit.Abstractions;

namespace StudyBible.Tests;

public class InterlinearFeedTests
{
    private readonly ITestOutputHelper _output;

    public InterlinearFeedTests(ITestOutputHelper output) => _output = output;

    private static ModuleReader OpenModule(string name) =>
        ModuleReader.Open(AwAuiTestData.Require(AwAuiTestData.ModuleFile(name), "module " + name));

    [Fact]
    public void Hebrew_chapter_groups_every_token_of_the_chapter_once()
    {
        using var module = OpenModule("oshb.sb");
        Assert.True(module.HasTokens, "oshb carries tokens");
        Assert.True(module.HasAlignment, "oshb carries alignment");
        var expected = module.ReadTokens("PSA", 119);
        var expectedAlignment = module.ReadAlignment("PSA", 119);
        Assert.True(expected.Count > 1000, "tokens=" + expected.Count);
        Assert.True(expectedAlignment.Count > 1000, "alignment=" + expectedAlignment.Count);

        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        Assert.Equal("oshb", feed.ModuleId);
        Assert.True(feed.RightToLeft, "oshb meta.direction is rtl");
        Assert.Equal(0, feed.VerseListReads);
        Assert.Equal(0, feed.VerseReads);
        Assert.Equal(0, feed.VerseBuilds);

        var verses = feed.Verses;
        Assert.Equal(1, feed.VerseListReads);
        Assert.Equal(0, feed.VerseReads);
        Assert.Equal(176, verses.Count);
        Assert.Equal(0, feed.VerseBuilds);

        var seen = new HashSet<(ushort Verse, ushort Seq)>();
        int words = 0;
        foreach (ushort number in verses)
        {
            var verse = feed.Verse(number);
            Assert.NotNull(verse);
            Assert.Equal(number, verse!.Verse);
            Assert.Equal(119u, verse.Chapter);
            Assert.True(verse.RightToLeft, "verse " + number + " is Hebrew");
            foreach (var word in verse.Words)
            {
                words++;
                Assert.True(seen.Add((number, word.Sequence)), "duplicate token " + number + ":" + word.Sequence);
                Assert.Equal(AlignLang.Heb, word.Lang);
                Assert.True(word.Surface.Length > 0, "empty surface at " + number + ":" + word.Sequence);
            }
        }
        Assert.Equal(expected.Count, words);
        Assert.Equal(expected.Count, seen.Count);

        // word for word against the module read: surface and sequence in order
        foreach (var group in expected.GroupBy(t => t.Verse))
        {
            var verse = feed.Verse(group.Key)!;
            var moduleWords = group.OrderBy(t => t.Seq).ToList();
            Assert.Equal(moduleWords.Count, verse.Words.Count);
            for (int i = 0; i < moduleWords.Count; i++)
            {
                Assert.Equal(moduleWords[i].Seq, verse.Words[i].Sequence);
                Assert.Equal(moduleWords[i].Surface, verse.Words[i].Surface);
                Assert.Equal(moduleWords[i].Lemma, verse.Words[i].Lemma);
            }
        }
        _output.WriteLine("oshb PSA 119: tokens=" + expected.Count + " verses=" + verses.Count);
    }

    [Fact]
    public void Hebrew_strong_comes_from_the_lemma_number_and_the_alignment_rows_stay_per_verse()
    {
        using var module = OpenModule("oshb.sb");
        var rows = module.ReadAlignment("PSA", 119).Where(a => a.Verse == 1).OrderBy(a => a.TokenSeq).ToList();
        Assert.NotEmpty(rows);
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var verse = feed.Verse(1);
        Assert.NotNull(verse);
        Assert.Equal(rows.Count, verse!.Alignment.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            Assert.Equal(rows[i].TokenSeq, verse.Alignment[i].TokenSeq);
            Assert.Equal(rows[i].Block, verse.Alignment[i].Block);
            Assert.Equal(rows[i].Span, verse.Alignment[i].Span);
        }
        // oshb keeps the Strong number in the lemma column and leaves strong empty, so the
        // feed reports the lemma number as the Strong code of the word.
        var first = verse.Words[0];
        Assert.True(first.Strong.Length > 0, "strong of PSA 119:1 word 0");
        Assert.Equal(first.Lemma, first.Strong);
        Assert.True(first.Strong.All(char.IsAsciiDigit), "strong=" + first.Strong);
    }

    [Fact]
    public void Hebrew_strong_covers_the_morphology_prefixes_of_the_lemma()
    {
        // 36 % of the oshb tokens carry a prefix chain in the lemma ("d/1980", "b/8451",
        // "c/d/4428"); word 3 and word 4 of PSA 119:1 are exactly those.
        using var module = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var verse = feed.Verse(1)!;
        Assert.Equal("d/1980", verse.Words[3].Lemma);
        Assert.Equal("1980", verse.Words[3].Strong);
        Assert.Equal("b/8451", verse.Words[4].Lemma);
        Assert.Equal("8451", verse.Words[4].Strong);
        Assert.Equal("835", verse.Words[0].Strong);
        Assert.Equal("3068", verse.Words[5].Strong);

        // the whole chapter: every numeric lemma resolves, only the prefix-only lemmas
        // ("l", "b" — no number in them) stay without a Strong
        int placed = 0, missing = 0;
        foreach (ushort number in feed.Verses)
        {
            foreach (var word in feed.Verse(number)!.Words)
            {
                if (word.Strong.Length > 0)
                {
                    Assert.True(word.Strong.All(char.IsAsciiDigit), "strong=" + word.Strong);
                    placed++;
                }
                else
                {
                    missing++;
                }
            }
        }
        Assert.Equal(1064, placed + missing);
        Assert.Equal(1046, placed);
        Assert.Equal(18, missing);
        _output.WriteLine("oshb PSA 119: strong " + placed + "/" + (placed + missing));
    }

    [Fact]
    public async Task Dispose_waits_for_reads_in_flight_and_later_reads_throw()
    {
        string path = AwAuiTestData.Require(AwAuiTestData.ModuleFile("oshb.sb"), "module oshb.sb");
        // several rounds so the dispose lands in the middle of a chapter read at least once:
        // whatever a reader gets, it is an ObjectDisposedException and never a failure from a
        // connection closed under it
        for (int round = 0; round < 5; round++)
        {
            var feed = InterlinearFeed.Open(path, "PSA", 119);
            var readers = new List<Task<int>>();
            for (int t = 0; t < 4; t++)
            {
                readers.Add(Task.Run(() =>
                {
                    int read = 0;
                    try
                    {
                        for (ushort verse = 1; verse <= 176; verse++)
                        {
                            if (feed.Verse(verse) is { Words.Count: > 0 })
                            {
                                read++;
                            }
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                    }
                    return read;
                }));
            }
            await Task.Delay(1);
            feed.Dispose();
            await Task.WhenAll(readers.ToArray());
            Assert.All(readers, t => Assert.InRange(t.Result, 0, 176));
            Assert.Throws<ObjectDisposedException>(() => feed.Verse(1));
            Assert.Throws<ObjectDisposedException>(() => { var _ = feed.Verses; });
            feed.Dispose();
        }
    }

    [Fact]
    public void The_feed_reads_the_windows_of_the_verses_a_screen_shows_and_never_the_chapter()
    {
        // OQ 103: a screen shows about 15 verses of a chapter. The feed pays for the verse
        // listing plus one token read and one alignment read for the window of 16 verses that
        // holds them, so the rows and blobs of the rest of the psalm are never read
        using var module = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var verses = feed.Verses;
        Assert.Equal(176, verses.Count);
        Assert.Equal(1, feed.VerseListReads);
        Assert.Equal(0, feed.VerseReads);

        for (int i = 0; i < 15; i++)
        {
            Assert.NotNull(feed.Verse(verses[i]));
        }
        Assert.Equal(15, feed.VerseBuilds);
        Assert.Equal(1, feed.VerseReads);

        // word for word against the module read of the same verses, Strong included
        var expected = module.ReadTokens("PSA", 119, verses[0], verses[14]);
        int words = 0;
        foreach (var group in expected.GroupBy(t => t.Verse))
        {
            var verse = feed.Verse(group.Key)!;
            var moduleWords = group.OrderBy(t => t.Seq).ToList();
            Assert.Equal(moduleWords.Count, verse.Words.Count);
            for (int i = 0; i < moduleWords.Count; i++)
            {
                Assert.Equal(moduleWords[i].Seq, verse.Words[i].Sequence);
                Assert.Equal(moduleWords[i].Surface, verse.Words[i].Surface);
                Assert.Equal(moduleWords[i].EffectiveStrong, verse.Words[i].Strong);
                words++;
            }
        }
        Assert.Equal(expected.Count, words);

        // scrolling to the end of the psalm costs one more window, never the chapter
        Assert.NotNull(feed.Verse(verses[170]));
        Assert.Equal(2, feed.VerseReads);
        Assert.NotNull(feed.Verse(verses[171]));
        Assert.Equal(2, feed.VerseReads);
        _output.WriteLine("oshb PSA 119: 15 visible verses = " + expected.Count + " tokens, 1 window of 16 verses; the chapter is 1064 tokens");
    }

    [Fact]
    public void A_verse_probed_after_its_neighbour_shares_the_window_and_keeps_one_copy_of_its_rows()
    {
        // the review repro: 10 -> 9 -> 11. The window of verse 10 (10..25) already holds verse
        // 11, and the window of verse 9 (9..24) covers 10..24 again; overlapping refills must
        // not group a verse twice
        using var module = OpenModule("oshb.sb");
        var expectedWords = module.ReadTokens("PSA", 119);
        var expectedAlignment = module.ReadAlignment("PSA", 119);
        using var feed = InterlinearFeed.Open(module, "PSA", 119);

        Assert.NotNull(feed.Verse(10));
        Assert.NotNull(feed.Verse(9));
        var eleventh = feed.Verse(11)!;
        Assert.Equal(2, feed.VerseReads);

        foreach (ushort number in new ushort[] { 9, 10, 11 })
        {
            var moduleWords = expectedWords.Where(t => t.Verse == number).OrderBy(t => t.Seq).ToList();
            var words = feed.Verse(number)!.Words;
            Assert.Equal(moduleWords.Count, words.Count);
            Assert.Equal(moduleWords.Select(t => t.Seq), words.Select(w => w.Sequence));
            Assert.Equal(moduleWords.Select(t => t.Surface), words.Select(w => w.Surface));

            var moduleRows = expectedAlignment.Where(a => a.Verse == number).OrderBy(a => a.TokenSeq).ToList();
            var rows = feed.Verse(number)!.Alignment;
            Assert.Equal(moduleRows.Count, rows.Count);
            Assert.Equal(moduleRows.Select(a => a.TokenSeq), rows.Select(a => a.TokenSeq));
            Assert.Equal(moduleRows.Select(a => a.Span), rows.Select(a => a.Span));
        }
        Assert.Equal(expectedWords.Count(t => t.Verse == 11), eleventh.Words.Count);
        _output.WriteLine("oshb PSA 119: probe 10 -> 9 -> 11 = " + eleventh.Words.Count + " words of verse 11");
    }

    [Fact]
    public void Window_seams_and_the_short_last_window_of_the_chapter_read_every_verse_once()
    {
        // 1, 16, 17, 31, 32 cross the 16 verse seams, 175 and 176 are the short last window
        using var module = OpenModule("oshb.sb");
        var expectedWords = module.ReadTokens("PSA", 119);
        var expectedAlignment = module.ReadAlignment("PSA", 119);
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        ushort[] probes = { 16, 17, 1, 32, 31, 175, 176, 176, 17 };
        foreach (ushort number in probes)
        {
            Assert.NotNull(feed.Verse(number));
        }
        // four windows: 16..31, 1..16 (verse 16 of the seam is already read), 32..47 and the
        // short 175..190 tail; the probes inside an already read window cost nothing
        Assert.Equal(4, feed.VerseReads);

        foreach (ushort number in probes)
        {
            var moduleWords = expectedWords.Where(t => t.Verse == number).OrderBy(t => t.Seq).ToList();
            var words = feed.Verse(number)!.Words;
            Assert.Equal(moduleWords.Select(t => t.Seq), words.Select(w => w.Sequence));
            Assert.Equal(moduleWords.Select(t => t.Surface), words.Select(w => w.Surface));
            Assert.Equal(expectedAlignment.Count(a => a.Verse == number), feed.Verse(number)!.Alignment.Count);
        }

        // the whole chapter through the feed: every token of the module, none twice
        var seen = new HashSet<(ushort Verse, ushort Seq)>();
        int wordsBuilt = 0;
        int alignmentBuilt = 0;
        foreach (ushort number in feed.Verses)
        {
            var verse = feed.Verse(number)!;
            alignmentBuilt += verse.Alignment.Count;
            foreach (var word in verse.Words)
            {
                Assert.True(seen.Add((number, word.Sequence)), "duplicate token " + number + ":" + word.Sequence);
                wordsBuilt++;
            }
        }
        Assert.Equal(expectedWords.Count, wordsBuilt);
        Assert.Equal(expectedWords.Count, seen.Count);
        Assert.Equal(expectedAlignment.Count, alignmentBuilt);
        _output.WriteLine("oshb PSA 119: chapter through the feed = " + wordsBuilt + " tokens, " + feed.VerseReads + " windows");
    }

    [Fact]
    public void An_alignment_only_verse_read_after_a_verse_with_tokens_does_not_throw()
    {
        // the synthetic module carries tokens for verse 1 and alignment rows for verses 1 and
        // 2; reading verse 2 after verse 1 must not look for token rows it does not have
        string path = SyntheticModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var translation = new Chapter
            {
                Number = 1,
                Blocks =
                {
                    new Block
                    {
                        Marker = "p",
                        Spans =
                        {
                            new Span.Verse(1), new Span.Text("Первый", string.Empty, string.Empty),
                            new Span.Verse(2), new Span.Text("Второй", string.Empty, string.Empty),
                        },
                    },
                },
            };
            using var feed = InterlinearFeed.Open(module, "GEN", 1, translation);
            var first = feed.Verse(1)!;
            Assert.Single(first.Words);
            Assert.Single(first.Alignment);

            // verse 2 sits inside the window verse 1 read and has no tokens of its own
            var second = feed.Verse(2)!;
            Assert.Empty(second.Words);
            Assert.Equal(2, second.Alignment.Count);
            Assert.Equal("Второй", second.Translation.Trim());
            Assert.Equal(1, feed.VerseReads);

            // a verse with no rows of either kind and no translation is still absent
            Assert.Null(feed.Verse(3));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verses_and_words_do_not_hand_out_the_feed_cache()
    {
        using var module = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var verses = feed.Verses;
        Assert.IsNotType<List<ushort>>(verses);
        var verse = feed.Verse(1)!;
        Assert.IsNotType<List<InterlinearWord>>(verse.Words);
        Assert.IsNotType<List<ModuleAlignEntry>>(verse.Alignment);
        Assert.True(((ICollection<ushort>)verses).IsReadOnly, "verses are read-only");
        Assert.True(((ICollection<InterlinearWord>)verse.Words).IsReadOnly, "words are read-only");
        Assert.True(((ICollection<ModuleAlignEntry>)verse.Alignment).IsReadOnly, "alignment is read-only");
        Assert.Throws<NotSupportedException>(() =>
            ((IList<ModuleAlignEntry>)verse.Alignment).Add(new ModuleAlignEntry(1, 0, 0, 0)));
        Assert.Throws<NotSupportedException>(() => ((IList<InterlinearWord>)verse.Words).Clear());
    }

    [Fact]
    public void A_failed_chapter_read_is_not_cached_and_fails_the_same_way_again()
    {
        // the handle goes away before the chapter is read: the read throws, and the feed must
        // stay untouched — the next access fails the same way instead of serving half a state
        using var module = OpenModule("oshb.sb");
        var feed = InterlinearFeed.Open(module, "PSA", 119);
        module.Dispose();
        var first = Assert.ThrowsAny<Exception>(() => feed.Verse(1));
        var second = Assert.ThrowsAny<Exception>(() => feed.Verse(1));
        Assert.NotEqual(typeof(NullReferenceException), second.GetType());
        Assert.Equal(first.GetType(), second.GetType());
        Assert.ThrowsAny<Exception>(() => { var _ = feed.Verses; });
        Assert.Equal(0, feed.VerseListReads);
        Assert.Equal(0, feed.VerseReads);
        Assert.Equal(0, feed.VerseBuilds);
        feed.Dispose();
    }

    [Fact]
    public void A_verse_without_tokens_still_gets_a_copy_of_its_alignment()
    {
        // a module where verse 2 carries alignment rows but no tokens: the feed reaches the
        // branch that returns a verse of translation text only, and its alignment must be a
        // read-only copy like every other view the feed hands out
        string path = SyntheticModule();
        try
        {
            using var module = ModuleReader.Open(path);
            var translation = new Chapter
            {
                Number = 1,
                Blocks =
                {
                    new Block
                    {
                        Marker = "p",
                        Spans =
                        {
                            new Span.Verse(1), new Span.Text("Первый", string.Empty, string.Empty),
                            new Span.Verse(2), new Span.Text("Второй", string.Empty, string.Empty),
                        },
                    },
                },
            };
            using var feed = InterlinearFeed.Open(module, "GEN", 1, translation);
            Assert.Equal(new ushort[] { 1, 2 }, feed.Verses);
            var verse = feed.Verse(2)!;
            Assert.Empty(verse.Words);
            Assert.Equal("Второй", verse.Translation.Trim());
            Assert.Equal(2, verse.Alignment.Count);
            Assert.IsNotType<List<ModuleAlignEntry>>(verse.Alignment);
            Assert.True(((ICollection<ModuleAlignEntry>)verse.Alignment).IsReadOnly, "alignment is read-only");
            Assert.Throws<NotSupportedException>(() =>
                ((IList<ModuleAlignEntry>)verse.Alignment).Add(new ModuleAlignEntry(2, 0, 0, 0)));
            Assert.Throws<NotSupportedException>(() => ((IList<ModuleAlignEntry>)verse.Alignment).Clear());
            // the grouped verse with tokens is untouched by that
            var first = feed.Verse(1)!;
            Assert.Single(first.Words);
            Assert.Single(first.Alignment);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string SyntheticModule()
    {
        ModuleReader.EnsureProvider();
        string path = Path.Combine(AwAuiTestData.NewTempDir(), "sbm-m6-" + Guid.NewGuid().ToString("N") + ".sb");
        using var db = new SqliteConnection("Data Source=" + path);
        db.Open();
        Exec(db, @"
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL, ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL, marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL, seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER, verse INTEGER, start INTEGER, len INTEGER, style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '', caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
CREATE TABLE tokens(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, seq INTEGER NOT NULL, surface TEXT NOT NULL DEFAULT '', lemma TEXT NOT NULL DEFAULT '', strong TEXT NOT NULL DEFAULT '', morph TEXT NOT NULL DEFAULT '', gloss TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, verse, seq));
CREATE TABLE alignment(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL, token_seq INTEGER NOT NULL, block INTEGER NOT NULL, span INTEGER NOT NULL, PRIMARY KEY(book_id, chapter, verse, token_seq));
INSERT INTO meta VALUES('format_version','1'),('id','m6-synthetic'),('title','M6'),('language','heb'),('direction','rtl'),('versification','rsc'),('name_profile','syn'),('book_order','syn'),('version','1'),('required','');
INSERT INTO books VALUES(1,'GEN',1,'Бытие');
INSERT INTO tokens VALUES(1,1,1,0,'אָדָ֥ם','121','','','');
INSERT INTO alignment VALUES(1,1,1,0,0,1),(1,1,2,0,0,2),(1,1,2,1,0,3);
PRAGMA application_id=" + 0x53424D31);
        return path;
    }

    private static void Exec(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Hebrew_strong_reads_the_trailing_plus_of_the_lemma()
    {
        // 800 oshb tokens carry a trailing "+" in the lemma ("1177+", "c/6214+"); the number
        // is in front of it and the feed reports it
        using var module = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(module, "1CH", 1);
        var verse = feed.Verse(49)!;
        Assert.Equal("1177+", verse.Words[4].Lemma);
        Assert.Equal("1177", verse.Words[4].Strong);
        Assert.Equal("1177", verse.Words[5].Strong);

        using var chapter2 = InterlinearFeed.Open(module, "1CH", 2);
        var verse16 = chapter2.Verse(16)!;
        Assert.Equal("c/6214+", verse16.Words[7].Lemma);
        Assert.Equal("6214", verse16.Words[7].Strong);
        var verse24 = chapter2.Verse(24)!;
        Assert.Equal("b/3613+", verse24.Words[3].Lemma);
        Assert.Equal("3613", verse24.Words[3].Strong);
        // a prefix-only lemma has no number to give, and it is the only case left
        Assert.Equal("l", verse24.Words[9].Lemma);
        Assert.Equal(string.Empty, verse24.Words[9].Strong);
    }

    [Fact]
    public void Greek_chapter_carries_strong_and_morphology_and_reads_left_to_right()
    {
        using var module = OpenModule("ugnt.sb");
        var expected = module.ReadTokens("JHN", 1);
        Assert.NotEmpty(expected);
        using var feed = InterlinearFeed.Open(module, "JHN", 1);
        Assert.False(feed.RightToLeft, "ugnt meta.direction is ltr");
        var verse = feed.Verse(1);
        Assert.NotNull(verse);
        Assert.False(verse!.RightToLeft);
        Assert.Equal(17, verse.Words.Count);
        Assert.Equal("ἐν", verse.Words[0].Surface);
        Assert.Equal("G17220", verse.Words[0].Strong);
        Assert.Equal("ἀρχῇ", verse.Words[1].Surface);
        Assert.Equal("G07460", verse.Words[1].Strong);
        foreach (var word in verse.Words)
        {
            Assert.Equal(AlignLang.Grk, word.Lang);
            Assert.True(word.Strong.Length > 0, "strong of " + word.Surface);
            Assert.True(word.Morph.Length > 0, "morph of " + word.Surface);
        }
        // the verse text keeps its polytonic accents: rough breathing and circumflex survive
        Assert.Contains('\u1F00', verse.Words[1].Surface);
        Assert.Contains('\u1FC7', verse.Words[1].Surface);
        _output.WriteLine("ugnt JHN 1: tokens=" + expected.Count + " verses=" + feed.Verses.Count);
    }

    [Fact]
    public void Verses_are_grouped_once_and_reused()
    {
        using var module = OpenModule("oshb.sb");
        using var feed = InterlinearFeed.Open(module, "PSA", 119);
        var first = feed.Verse(1);
        Assert.Equal(1, feed.VerseBuilds);
        var again = feed.Verse(1);
        Assert.Same(first, again);
        Assert.Equal(1, feed.VerseBuilds);
        Assert.Equal(1, feed.VerseListReads);
        Assert.Equal(1, feed.VerseReads);

        var second = feed.Verse(2);
        Assert.NotSame(first, second);
        Assert.Equal(2, feed.VerseBuilds);
        // verse 2 of the same window: no second read
        Assert.Equal(1, feed.VerseReads);

        Assert.Null(feed.Verse(9999));
        Assert.Equal(2, feed.VerseBuilds);
    }

    [Fact]
    public void Translation_verse_text_joins_the_originals_and_only_visible_verses_are_built()
    {
        using var originals = OpenModule("oshb.sb");
        using var translations = OpenModule("engbsb.sb");
        var chapter = translations.ReadChapter("PSA", 119);
        Assert.NotNull(chapter);
        using var feed = InterlinearFeed.Open(originals, "PSA", 119, chapter);
        Assert.Equal(176, feed.Verses.Count);
        var verse = feed.Verse(1)!;
        Assert.False(string.IsNullOrWhiteSpace(verse.Translation), "PSA 119:1 translation");
        Assert.StartsWith("Blessed", verse.Translation, StringComparison.OrdinalIgnoreCase);
        Assert.True(verse.Words.Count > 5, "words=" + verse.Words.Count);
        _output.WriteLine("PSA 119:1 en: " + verse.Translation);

        // the feed read the listing and one window of verses: nothing else is grouped yet
        Assert.Equal(1, feed.VerseListReads);
        Assert.Equal(1, feed.VerseReads);
        Assert.Equal(1, feed.VerseBuilds);
    }

    [Fact]
    public void Feed_opened_by_path_owns_and_closes_its_reader()
    {
        string path = AwAuiTestData.Require(AwAuiTestData.ModuleFile("ugnt.sb"), "module ugnt.sb");
        using var feed = InterlinearFeed.Open(path, "JHN", 1);
        Assert.Equal("ugnt", feed.ModuleId);
        Assert.Equal(51, feed.Verses.Count);
        var verse = feed.Verse(1);
        Assert.NotNull(verse);
        Assert.Equal(AlignLang.Grk, verse!.Words[0].Lang);
    }

    [Fact]
    public void AppServices_opens_an_interlinear_feed_over_the_catalog()
    {
        string dir = AwAuiTestData.NewTempDir();
        string modules = System.IO.Path.Combine(dir, "modules");
        AwAuiTestData.LinkModule(modules, "oshb.sb");
        using var services = AppServices.Create(dataDirectory: dir, userDataPath: AwAuiTestData.NewTempUserData());
        Assert.Equal("oshb", services.InterlinearModuleId);
        using var feed = services.OpenInterlinear(new ChapterRef("PSA", 119));
        Assert.NotNull(feed);
        Assert.Equal("oshb", feed!.ModuleId);
        Assert.Equal(176, feed.Verses.Count);
        var verse = feed.Verse(1);
        Assert.NotNull(verse);
        Assert.True(verse!.RightToLeft);
    }
}
