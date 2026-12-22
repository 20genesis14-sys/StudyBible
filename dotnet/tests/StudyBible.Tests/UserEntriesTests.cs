using System;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// User-record helpers and writes of Stage 4 M3 (oracle: flutter state.dart splitNote/joinNote
/// and kHighlightColors, frag.dart fragJson/fragParse, chapter_renderer highlight planning,
/// bookmarks_screen ordering and batching). The format goldens pin byte parity with what the
/// Flutter oracle writes into userdata.db, so a database written by one app reads in the other.
/// </summary>
public class UserEntriesTests
{
    // ---------- note title/body packing (oracle state.dart splitNote/joinNote) ----------

    [Fact]
    public void Note_splitting_follows_the_unit_separator()
    {
        Assert.Equal(("Заголовок", "тело"), UserEntries.SplitNote("Заголовок\u001Fтело"));
        Assert.Equal(("", "тело"), UserEntries.SplitNote("тело"));
        Assert.Equal(("", ""), UserEntries.SplitNote(null));
        Assert.Equal(("", ""), UserEntries.SplitNote(""));
        // Only the first separator splits — the body may carry separators of its own.
        Assert.Equal(("t", "b\u001Fc"), UserEntries.SplitNote("t\u001Fb\u001Fc"));
    }

    [Fact]
    public void Note_joining_drops_an_empty_title_like_the_oracle()
    {
        Assert.Equal("тело", UserEntries.JoinNote("", "тело"));
        Assert.Equal("Заголовок\u001Fтело", UserEntries.JoinNote("Заголовок", "тело"));
        Assert.Equal("Заголовок\u001F", UserEntries.JoinNote("Заголовок", ""));
        var (title, body) = UserEntries.SplitNote(UserEntries.JoinNote("титул", "содержание"));
        Assert.Equal("титул", title);
        Assert.Equal("содержание", body);
    }

    // ---------- frag selector JSON (oracle frag.dart fragJson — byte parity) ----------

    [Fact]
    public void FragJson_is_byte_identical_with_the_dart_encoder()
    {
        // Dart jsonEncode of the selector literal: key order exact/pre/post, no spaces,
        // non-ASCII unescaped, the control shortcuts and quote/backslash escaping of the
        // Dart stringifier.
        Assert.Equal("{\"exact\":\"слово\",\"pre\":\"\",\"post\":\"\"}",
            UserEntries.FragJson("слово", "", ""));
        Assert.Equal("{\"exact\":\"a\",\"pre\":\"bc\",\"post\":\"de\"}",
            UserEntries.FragJson("a", "bc", "de"));
        Assert.Equal("{\"exact\":\"a\\\"b\",\"pre\":\"\",\"post\":\"\"}",
            UserEntries.FragJson("a\"b", "", ""));
        Assert.Equal("{\"exact\":\"a\\nb\",\"pre\":\"\",\"post\":\"\"}",
            UserEntries.FragJson("a\nb", "", ""));
        Assert.Equal("{\"exact\":\"a\\tb\",\"pre\":\"x\\\\y\",\"post\":\"\"}",
            UserEntries.FragJson("a\tb", "x\\y", ""));
    }

    [Fact]
    public void FragParse_round_trips_and_rejects_broken_payloads()
    {
        var sel = UserEntries.FragParse(UserEntries.FragJson("кусок", "до", "после"));
        Assert.NotNull(sel);
        Assert.Equal("кусок", sel.Value.Exact);
        Assert.Equal("до", sel.Value.Pre);
        Assert.Equal("после", sel.Value.Post);
        Assert.Null(UserEntries.FragParse(null));
        Assert.Null(UserEntries.FragParse(""));
        Assert.Null(UserEntries.FragParse("not json"));
        Assert.Null(UserEntries.FragParse("[1,2]"));
        Assert.Null(UserEntries.FragParse("{\"pre\":\"x\"}"));
        // Non-string values coerce, the way Dart string interpolation coerces them.
        var numeric = UserEntries.FragParse("{\"exact\":5}");
        Assert.NotNull(numeric);
        Assert.Equal("5", numeric.Value.Exact);
    }

    // ---------- highlight colours (oracle state.dart kHighlightColors) ----------

    [Fact]
    public void Highlight_colours_match_the_oracle_table()
    {
        var expected = new[]
        {
            ("yellow", "#FFC34D"), ("green", "#66B96B"), ("blue", "#5C9BD6"),
            ("pink", "#E08BB0"), ("purple", "#9B7FD4"), ("orange", "#E8963C"),
        };
        Assert.Equal(expected.Length, UserEntries.HighlightColors.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], UserEntries.HighlightColors[i]);
        }
        Assert.Equal("#66B96B", UserEntries.HighlightHex("green"));
        // Legacy and unknown names fall back to yellow, as the oracle's colour lookup does.
        Assert.Equal("#FFC34D", UserEntries.HighlightHex(null));
        Assert.Equal("#FFC34D", UserEntries.HighlightHex("cerulean"));
    }

    [Fact]
    public void Highlight_tint_stays_a_six_digit_hex_colour()
    {
        Assert.Matches("^#[0-9A-F]{6}$", UserEntries.HighlightTint("#FFC34D", dark: false));
        Assert.Matches("^#[0-9A-F]{6}$", UserEntries.HighlightTint("#FFC34D", dark: true));
        Assert.NotEqual(UserEntries.HighlightTint("#FFC34D", dark: false),
            UserEntries.HighlightTint("#FFC34D", dark: true));
    }

    // ---------- highlight planning (oracle chapter_renderer) ----------

    [Fact]
    public void PlanHighlightFrag_whole_verse_when_selection_covers_it()
    {
        string verse = "В начале сотворил Бог небо и землю.";
        string? frag = UserEntries.PlanHighlightFrag(verse, verse, out bool whole);
        Assert.True(whole);
        Assert.Equal("", frag);
        frag = UserEntries.PlanHighlightFrag(verse, "  " + verse + " ", out whole);
        Assert.True(whole);
        Assert.Equal("", frag);
    }

    [Fact]
    public void PlanHighlightFrag_fragment_carries_exactly_thirty_char_windows()
    {
        string verse = "В начале сотворил Бог небо и землю. Земля же была безвидна и пуста.";
        string? frag = UserEntries.PlanHighlightFrag(verse, "небо и землю", out bool whole);
        Assert.False(whole);
        Assert.NotNull(frag);
        var sel = UserEntries.FragParse(frag);
        Assert.NotNull(sel);
        // Exact oracle selector: the fragment verbatim and exactly 30 chars either side
        // (the pre here is short only because the verse starts 22 chars before the fragment).
        Assert.Equal("небо и землю", sel.Value.Exact);
        Assert.Equal("В начале сотворил Бог ", sel.Value.Pre);
        Assert.Equal(". Земля же была безвидна и пус", sel.Value.Post);
        Assert.Equal(30, sel.Value.Post.Length);
    }

    [Fact]
    public void PlanHighlightFrag_windows_clip_at_the_verse_edges()
    {
        string verse = "В начале сотворил Бог небо и землю. Земля же была безвидна и пуста.";
        // Fragment at the very start: no pre, a full 30-char post.
        string? start = UserEntries.PlanHighlightFrag(verse, "В начале", out _);
        Assert.NotNull(start);
        var s = UserEntries.FragParse(start);
        Assert.NotNull(s);
        Assert.Equal("В начале", s.Value.Exact);
        Assert.Equal("", s.Value.Pre);
        Assert.Equal(" сотворил Бог небо и землю. Зе", s.Value.Post);
        Assert.Equal(30, s.Value.Post.Length);
        // Fragment at the very end: a full 30-char pre, the trailing period left as post —
        // normalization drops punctuation from the matched range, so the exact is the letters.
        string? end = UserEntries.PlanHighlightFrag(verse, "и пуста.", out _);
        Assert.NotNull(end);
        var e = UserEntries.FragParse(end);
        Assert.NotNull(e);
        Assert.Equal("и пуста", e.Value.Exact);
        Assert.Equal("землю. Земля же была безвидна ", e.Value.Pre);
        Assert.Equal(".", e.Value.Post);
        Assert.Equal(30, e.Value.Pre.Length);
    }

    [Fact]
    public void PlanHighlightFrag_missing_fragment_writes_nothing()
    {
        string verse = "В начале сотворил Бог небо и землю.";
        Assert.Null(UserEntries.PlanHighlightFrag(verse, "нет таких слов здесь", out _));
    }

    [Fact]
    public void FragRanges_locate_the_fragment_in_the_verse()
    {
        string verse = "В начале сотворил Бог небо и землю.";
        string? frag = UserEntries.PlanHighlightFrag(verse, "небо и землю", out _);
        var ranges = UserEntries.FragRanges(verse, frag);
        Assert.Single(ranges);
        Assert.Equal("небо и землю", verse.Substring(ranges[0].Start, ranges[0].End - ranges[0].Start));
        Assert.Empty(UserEntries.FragRanges(verse, ""));
    }

    // ---------- clash test (oracle chapter_renderer highlight planning) ----------

    [Fact]
    public void HighlightClashes_whole_verse_clashes_with_anything()
    {
        string verse = "В начале сотворил Бог небо и землю. Земля же была безвидна и пуста.";
        // A whole-verse record covers the whole verse: no new heavy range fits.
        var whole = Entry(frag: "");
        Assert.True(UserEntries.HighlightClashes(verse, new[] { whole }, ""));
        string? frag = UserEntries.PlanHighlightFrag(verse, "небо и землю", out _);
        Assert.NotNull(frag);
        Assert.True(UserEntries.HighlightClashes(verse, new[] { whole }, frag));
        // No existing records -> no clash.
        Assert.False(UserEntries.HighlightClashes(verse, Array.Empty<UserEntry>(), frag));
    }

    [Fact]
    public void HighlightClashes_overlapping_frag_ranges_clash()
    {
        string verse = "В начале сотворил Бог небо и землю. Земля же была безвидна и пуста.";
        string? first = UserEntries.PlanHighlightFrag(verse, "небо и землю", out _);
        string? second = UserEntries.PlanHighlightFrag(verse, "и землю. Земля", out _);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.True(UserEntries.HighlightClashes(verse, new[] { Entry(frag: first) }, second));
        // The same fragment twice is a clash as well.
        Assert.True(UserEntries.HighlightClashes(verse, new[] { Entry(frag: first!) }, first));
        // A new whole-verse record clashes with any fragment.
        Assert.True(UserEntries.HighlightClashes(verse, new[] { Entry(frag: first!) }, ""));
    }

    [Fact]
    public void HighlightClashes_disjoint_frag_writes()
    {
        string verse = "В начале сотворил Бог небо и землю. Земля же была безвидна и пуста.";
        string? first = UserEntries.PlanHighlightFrag(verse, "В начале", out _);
        string? second = UserEntries.PlanHighlightFrag(verse, "и пуста.", out _);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.False(UserEntries.HighlightClashes(verse, new[] { Entry(frag: first!) }, second));
        // A fragment the verse does not carry cannot be placed: treat as a clash (write nothing).
        Assert.True(UserEntries.HighlightClashes(verse, new[] { Entry(frag: first!) },
            UserEntries.FragJson("нет тут такого", "", "")));
    }

    // ---------- list ordering and batching (oracle bookmarks_screen) ----------

    [Fact]
    public void IsUserEntry_drops_service_records()
    {
        Assert.True(UserEntries.IsUserEntry(Entry(module: "russyn", text: "yellow")));
        Assert.False(UserEntries.IsUserEntry(Entry(module: "*", text: "read")));
        Assert.False(UserEntries.IsUserEntry(Entry(module: "settings", text: "x")));
        Assert.False(UserEntries.IsUserEntry(Entry(module: "russyn", text: "hist")));
        Assert.False(UserEntries.IsUserEntry(Entry(module: "russyn", text: "hist:search")));
    }

    [Fact]
    public void OracleOrder_groups_by_module_then_newest_first()
    {
        var a1 = Entry(module: "a", created: 1);
        var a2 = Entry(module: "a", created: 3);
        var b1 = Entry(module: "b", created: 2);
        var ordered = UserEntries.OracleOrder(new[] { a1, b1, a2 });
        Assert.Equal(new[] { a2, a1, b1 }, ordered.ToArray());
    }

    [Fact]
    public void HighlightBatches_glue_one_gesture_by_created_colour_module()
    {
        var first = Entry(module: "m", text: "yellow", created: 100, verse: 4);
        var second = Entry(module: "m", text: "yellow", created: 100, verse: 5);
        var other = Entry(module: "m", text: "yellow", created: 200, verse: 6);
        var differentColor = Entry(module: "m", text: "green", created: 100, verse: 7);
        var batches = UserEntries.HighlightBatches(new[] { first, second, other, differentColor });
        Assert.Equal(3, batches.Count);
        var batch = batches.First(b => b.Count == 2);
        Assert.Contains(first, batch);
        Assert.Contains(second, batch);
    }

    [Fact]
    public void Tag_names_trim_and_rejoin_without_spaces()
    {
        Assert.Equal(new[] { "молитва", "вера" }, UserEntries.TagNames("молитва, вера , ,"));
        Assert.Equal("молитва,вера", UserEntries.JoinTags(" молитва , вера "));
        Assert.Equal("", UserEntries.JoinTags(" , ,"));
    }

    // ---------- round-trip through UserData (schema 4 store) ----------

    [Fact]
    public void Chapter_records_round_trip_through_userdata()
    {
        using var ud = UserData.Open(Path.Combine(AwAuiTestData.NewTempDir(), "userdata.db"));
        var gen = BookCode.Create("GEN");
        string noteId = ud.AddFrag(UserKind.Note, "russyn", gen, 1, 3,
            UserEntries.JoinNote("титул", "текст"), "контекст", "", new UserBind(), null);
        string hlId = ud.AddFrag(UserKind.Highlight, "russyn", gen, 1, 3,
            "yellow", "контекст", UserEntries.FragJson("небо", "", ""), new UserBind(), null);
        string markId = ud.AddFrag(UserKind.Mark, "russyn", gen, 1, 5, "", "контекст", "", new UserBind(), null);
        ud.AddFrag(UserKind.Tag, "russyn", gen, 1, 3, "молитва,вера", "контекст", "", new UserBind(), null);

        var chapter = ud.EntriesForChapter("russyn", gen, 1);
        Assert.Equal(4, chapter.Count);
        var note = chapter.Single(e => e.Kind == UserKind.Note);
        Assert.Equal("титул", UserEntries.SplitNote(note.Text).Title);
        Assert.Equal("текст", UserEntries.SplitNote(note.Text).Body);
        var hl = chapter.Single(e => e.Kind == UserKind.Highlight);
        Assert.Equal("yellow", hl.Text);
        var sel = UserEntries.FragParse(hl.Frag);
        Assert.NotNull(sel);
        Assert.Equal("небо", sel.Value.Exact);

        Assert.True(ud.Update(noteId, UserEntries.JoinNote("новый", "текст")));
        var updated = ud.EntriesForChapter("russyn", gen, 1).Single(e => e.Id == noteId);
        Assert.Equal("новый", UserEntries.SplitNote(updated.Text).Title);
        Assert.True(updated.Updated >= note.Updated);

        Assert.True(ud.Remove(hlId));
        Assert.Equal(3, ud.EntriesForChapter("russyn", gen, 1).Count);
        Assert.Contains(ud.All(), e => e.Id == hlId && e.Deleted > 0);
        Assert.True(ud.Remove(markId));
        Assert.Equal(2, ud.EntriesForChapter("russyn", gen, 1).Count);
    }

    [Fact]
    public void Batch_highlight_write_shares_one_created_timestamp()
    {
        // Oracle: one drag over several verses writes one record per verse with a shared
        // created — the bookmarks screen glues them back into one list item.
        using var ud = UserData.Open(Path.Combine(AwAuiTestData.NewTempDir(), "userdata.db"));
        var gen = BookCode.Create("GEN");
        long ts = 1700000000000;
        foreach (ushort verse in new ushort[] { 4, 5, 6 })
        {
            ud.AddFrag(UserKind.Highlight, "russyn", gen, 1, verse, "green", "ctx", "", new UserBind(), ts);
        }
        var entries = ud.EntriesForChapter("russyn", gen, 1);
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Equal(ts, e.Created));
        var batches = UserEntries.HighlightBatches(entries);
        Assert.Single(batches);
        Assert.Equal(3, batches[0].Count);
    }

    private static UserEntry Entry(string module = "m", string text = "x", long created = 0, ushort verse = 1, string frag = "") =>
        new() { Module = module, Text = text, Created = created, Verse = verse, Book = "GEN", Chapter = 1, Frag = frag };
}

/// <summary>
/// The AppServices user-records surface over a real catalog: binding metadata of the writing
/// module, the chapter read-back and the cross-cutting history feed. Live-data tests — they
/// fail loudly without STUDYBIBLE_DATA, as the rest of the AwAUI fixture tests do.
/// </summary>
public class UserEntriesServicesTests
{
    [Fact]
    public void AddUserEntry_binds_the_module_meta_and_canon_range()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = AwAuiTestData.NewTempDir();
        var modules = Path.Combine(dataDir, "modules");
        AwAuiTestData.LinkModule(modules, "russyn.sb");
        using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));

        string id = services.AddUserEntry(UserKind.Note, "russyn", "GEN", 1, 1, "титул\u001Fтело", "В начале сотворил Бог");
        Assert.NotEqual(string.Empty, id);
        var entries = services.ChapterEntries("russyn", "GEN", 1);
        var note = Assert.Single(entries);
        Assert.Equal(UserKind.Note, note.Kind);
        Assert.Equal("russyn", note.Module);
        // The binding carries the versification of russyn and a canon range, as the oracle's
        // entry_add writes them from the module meta.
        Assert.False(string.IsNullOrEmpty(note.Vrs));
        Assert.False(string.IsNullOrEmpty(note.CanonBook));

        Assert.Empty(services.ChapterEntries("russyn", "GEN", 2));
        Assert.Empty(services.ChapterEntries("other", "GEN", 1));

        Assert.True(services.UpdateUserEntry(id, "титул\u001Fновый"));
        Assert.True(services.RemoveUserEntry(id));
        Assert.Empty(services.ChapterEntries("russyn", "GEN", 1));
    }

    [Fact]
    public void Free_note_write_never_throws()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = AwAuiTestData.NewTempDir();
        var modules = Path.Combine(dataDir, "modules");
        AwAuiTestData.LinkModule(modules, "russyn.sb");
        using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));

        // Oracle free note: module '' and no book anchor — the row carries the empty book the
        // oracle's own free notes would, and lists back through the user-entries surface.
        string id = services.AddUserEntry(UserKind.Note, "", "", 0, 0, "свободная", "");
        Assert.NotEqual(string.Empty, id);
        var notes = services.UserEntriesOf(UserKind.Note);
        var free = Assert.Single(notes, n => n.Id == id);
        Assert.Equal(string.Empty, free.Book);
        Assert.Equal(string.Empty, free.Module);
    }

    [Fact]
    public void History_feed_mixes_chapters_searches_and_dict_newest_first()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = AwAuiTestData.NewTempDir();
        var modules = Path.Combine(dataDir, "modules");
        AwAuiTestData.LinkModule(modules, "russyn.sb");
        using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));

        services.TouchSearchHistory("милость");
        services.TouchDictHistory("H1234", "слово");
        var feed = services.HistoryFeed();
        Assert.True(feed.Count >= 2);
        Assert.Contains(feed, e => e.Text == "hist:search" && e.Context == "милость");
        Assert.Contains(feed, e => e.Text == "hist:dict" && e.Context.StartsWith("H1234|"));
        for (int i = 1; i < feed.Count; i++)
        {
            Assert.True(feed[i - 1].Updated >= feed[i].Updated);
        }
        services.TouchSearchHistory("милость");
        var again = services.HistoryFeed().Where(e => e.Text == "hist:search" && e.Context == "милость").ToList();
        Assert.Single(again);
    }
}
