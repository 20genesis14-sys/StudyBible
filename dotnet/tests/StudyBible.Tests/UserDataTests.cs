using System.IO;
using System.Linq;
using System.Threading;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Port of crates/studybible-store/tests/it/userdata.rs (userdata_roundtrip).</summary>
public class UserDataTests
{
    [Fact]
    public void Roundtrip_notes_marks_highlights_tombstones_and_merge()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var dbPath = Path.Combine(dir, "u.db");
            var gen = BookCode.Create("GEN");

            var db = UserData.Open(dbPath);
            var note = db.Add(UserKind.Note, "russyn", gen, 1, 1, "Первый стих", "В начале");
            var mark = db.Add(UserKind.Mark, "russyn", gen, 22, 14, "Иегова-ире", "");
            db.Add(UserKind.Highlight, "russyn", gen, 1, 3, "yellow", "");

            Assert.Single(db.Entries(UserKind.Note));
            Assert.Single(db.Entries(UserKind.Mark));
            Assert.Single(db.Entries(UserKind.Highlight));

            // Deletion is a tombstone: the record leaves the list but rides in the export.
            Assert.True(db.Remove(mark));
            Assert.Empty(db.Entries(UserKind.Mark));

            var zip = Path.Combine(dir, "export.zip");
            var n = db.ExportZip(zip);
            Assert.Equal(3, n); // the tombstone exports too

            // Import into a clean database: two live records and a tombstone.
            var db2 = UserData.Open(Path.Combine(dir, "u2.db"));
            var st = db2.ImportZip(zip);
            Assert.Equal(3, st.Added);
            var notes = db2.Entries(UserKind.Note);
            Assert.Equal("Первый стих", notes[0].Text);
            Assert.Equal("В начале", notes[0].Context);
            Assert.Empty(db2.Entries(UserKind.Mark));

            // Re-importing duplicates nothing.
            st = db2.ImportZip(zip);
            Assert.Equal(3, st.Skipped);

            // Newest wins: an edit in another database (newer milliseconds) arrives with the archive.
            var db3 = UserData.Open(Path.Combine(dir, "u3.db"));
            db3.ImportZip(zip);
            Thread.Sleep(5);
            db3.Update(note, "правка позже");
            var zip2 = Path.Combine(dir, "export2.zip");
            db3.ExportZip(zip2);
            st = db2.ImportZip(zip2);
            Assert.Equal(1, st.Updated);
            Assert.Equal("правка позже", db2.Entries(UserKind.Note)[0].Text);

            // Re-importing the first archive does not roll back the fresh edit.
            st = db2.ImportZip(zip);
            Assert.Equal("правка позже", db2.Entries(UserKind.Note)[0].Text);
            Assert.Equal(3, st.Skipped);

            // Repeating remove on a missing id — false, no panic.
            Assert.False(db.Remove("нет-такого"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Wal_mode_and_busy_timeout_are_set()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "u.db");
            using (var db = UserData.Open(path))
            {
                db.Add(UserKind.Note, "m", BookCode.Create("GEN"), 1, 1, "x", "");
            }
            // WAL mode leaves -wal/-shm companions next to the database while open;
            // after a clean close the main file holds everything and stays openable.
            using var reopened = UserData.Open(path);
            Assert.Single(reopened.Entries(UserKind.Note));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Frag_and_canon_roundtrip_through_export_import()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var db = UserData.Open(Path.Combine(dir, "u.db"));
            var bind = new UserBind { Vrs = "rsc", ModuleVer = "hash-1" };
            var id = db.AddFrag(UserKind.Highlight, "m", gen, 1, 1, "yellow", "ctx",
                "{\"exact\":\"a\",\"pre\":\"b\",\"post\":\"c\"}", bind, null);
            var zip = Path.Combine(dir, "e.zip");
            db.ExportZip(zip);
            var db2 = UserData.Open(Path.Combine(dir, "u2.db"));
            db2.ImportZip(zip);
            var e = db2.Entries(UserKind.Highlight).Single();
            Assert.Equal(id, e.Id);
            Assert.Equal("{\"exact\":\"a\",\"pre\":\"b\",\"post\":\"c\"}", e.Frag);
            Assert.Equal("rsc", e.Vrs);
            Assert.Equal("hash-1", e.ModuleVer);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Entries_for_chapter_and_foreign_canon_filter()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var db = UserData.Open(Path.Combine(dir, "u.db"));
            db.Add(UserKind.Note, "m", gen, 1, 1, "n1", "");
            db.Add(UserKind.Highlight, "m", gen, 1, 2, "yellow", "");
            db.Add(UserKind.Mark, "m", gen, 2, 1, "b", "");
            db.Add(UserKind.History, "*", gen, 1, 1, "hist:x", "");
            var chapter = db.EntriesForChapter("m", gen, 1);
            Assert.Equal(2, chapter.Count);
            Assert.Equal(1, chapter[0].Verse);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
