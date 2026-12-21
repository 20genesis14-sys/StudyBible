using System.Collections.Generic;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Port of crates/studybible-store/tests/it/userdata_relink.rs. The Rust oracle builds real
/// .sb modules; here the module surface behind IRelinkModule is faked with the same verse
/// texts, so the relink logic itself is compared like-for-like.
/// </summary>
public class UserDataRelinkTests
{
    private sealed class FakeModule : IRelinkModule
    {
        private readonly Dictionary<(ushort Ch, ushort V), string> _verses = new();

        public FakeModule(string versification, string moduleVer, params string[] verses)
        {
            Versification = versification;
            ModuleVer = moduleVer;
            for (var i = 0; i < verses.Length; i++)
            {
                _verses[(1, (ushort)(i + 1))] = verses[i];
            }
        }

        public string Versification { get; }
        public string ModuleVer { get; }

        public string? VerseText(BookCode book, ushort chapter, ushort verse) =>
            _verses.TryGetValue((chapter, verse), out var t) ? t : null;
    }

    // Original edition: verse 1..4.
    private static readonly string[] Src =
    {
        "Первый стих.", "Второй стих.", "Третий стих.", "Четвёртый стих.",
    };

    // Updated edition: verse 1 changed and a fifth verse added.
    private static readonly string[] Src2 =
    {
        "Первый стих (испр).", "Второй стих.", "Третий стих.", "Четвёртый стих.", "Пятый стих.",
    };

    private static UserBind Bind(BookCode book)
    {
        var range = UserData.CanonRange(Versification.Builtin("rsc")!, new VerseKey(book, 1, 1));
        return new UserBind
        {
            Vrs = "rsc",
            ModuleVer = "hash-old",
            CanonFrom = range?.From,
            CanonTo = range?.To,
        };
    }

    [Fact]
    public void Relink_moves_to_nearby_verse()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var ud = UserData.Open(Path.Combine(dir, "u.db"));
            // The record hung on verse 1 with this context.
            var id = ud.AddEx(UserKind.Note, "m1", gen, 1, 1, "заметка", "Второй стих.", Bind(gen));

            // The module updated: verse 1 has a different text, «Второй стих.» is at v=2.
            var updated = new FakeModule("rsc", "hash-new", Src2);
            var s = ud.Relink(_ => updated);
            Assert.Equal(1, s.Moved);
            Assert.Empty(s.Orphaned);

            var e = ud.Entries(UserKind.Note).First(x => x.Id == id);
            Assert.Equal((ushort)2, e.Verse);
            Assert.Equal("rsc", e.Vrs);
            Assert.Equal(2u, e.Rev); // the move raised the revision for sync
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Orphan_when_context_gone()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var ud = UserData.Open(Path.Combine(dir, "u.db"));
            var id = ud.AddEx(UserKind.Note, "m1", gen, 1, 1, "", "Такого текста нет нигде", Bind(gen));

            var updated = new FakeModule("rsc", "hash-new", Src2);
            var s = ud.Relink(_ => updated);
            Assert.Equal(new List<string> { id }, s.Orphaned);
            // The record is untouched.
            var e = ud.Entries(UserKind.Note).First(x => x.Id == id);
            Assert.Equal((ushort)1, e.Verse);
            Assert.Equal(1u, e.Rev);
            // The orphan ids of the run persist in meta.
            Assert.Equal(new List<string> { id }, ud.OrphanIds());
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Missing_context_is_stamped_from_current_verse()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var ud = UserData.Open(Path.Combine(dir, "u.db"));
            // A schema-1-style record: no context, no vrs.
            var id = ud.Add(UserKind.Note, "m1", gen, 1, 2, "заметка", "");
            var module = new FakeModule("rsc", "hash-1", Src);
            var s = ud.Relink(_ => module);
            Assert.Equal(1, s.Stamped);
            var e = ud.Entries(UserKind.Note).First(x => x.Id == id);
            Assert.Equal("Второй стих.", e.Context);
            Assert.Equal("rsc", e.Vrs);
            Assert.Equal("hash-1", e.ModuleVer);
            // A second run sees the record as fresh.
            var s2 = ud.Relink(_ => module);
            Assert.Equal(1, s2.Fresh);
            Assert.Equal(0, s2.Stamped);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Uninstalled_module_is_skipped()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var ud = UserData.Open(Path.Combine(dir, "u.db"));
            ud.Add(UserKind.Note, "absent", gen, 1, 1, "n", "ctx");
            var s = ud.Relink(_ => null);
            Assert.Equal(1, s.Skipped);
            Assert.Equal(0, s.Checked);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Context_stamping_counts_unicode_scalars_not_utf16_units()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var ud = UserData.Open(Path.Combine(dir, "u.db"));
            var id = ud.Add(UserKind.Note, "m1", gen, 1, 1, "заметка", "");
            // 45 non-BMP letters (Gothic ahsa U+10330, two UTF-16 units each) + an ASCII tail.
            // Rust chars().take(40) captures 40 scalar values; UTF-16 Take(40) would capture
            // only 20 letters and could in principle split a surrogate pair.
            var letter = "\U00010330";
            var verseText = string.Concat(System.Linq.Enumerable.Repeat(letter, 45)) + "tail";
            var module = new FakeModule("rsc", "hash-1", verseText);
            var s = ud.Relink(_ => module);
            Assert.Equal(1, s.Stamped);
            var e = ud.Entries(UserKind.Note).First(x => x.Id == id);
            Assert.Equal(40, e.Context.EnumerateRunes().Count());
            Assert.Equal(80, e.Context.Length); // 40 complete surrogate pairs, none split
            Assert.Equal(string.Concat(System.Linq.Enumerable.Repeat(letter, 40)), e.Context);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
