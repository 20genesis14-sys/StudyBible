using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Port of crates/studybible-store/tests/it/userdata_extra.rs.</summary>
public class UserDataExtraTests
{
    [Fact]
    public void Tombstone_propagates_on_import()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var db1 = UserData.Open(Path.Combine(dir, "a.db"));
            var db2 = UserData.Open(Path.Combine(dir, "b.db"));

            var id = db1.Add(UserKind.Note, "syn", gen, 1, 1, "текст", "");
            var z1 = Path.Combine(dir, "1.zip");
            db1.ExportZip(z1);
            db2.ImportZip(z1);
            Assert.Single(db2.Entries(UserKind.Note));

            // Delete in the second database, import back into the first — must disappear.
            Thread.Sleep(5);
            db2.Remove(id);
            var z2 = Path.Combine(dir, "2.zip");
            db2.ExportZip(z2);
            var s = db1.ImportZip(z2);
            Assert.Equal(1, s.Updated); // the tombstone updated the record
            Assert.Empty(db1.Entries(UserKind.Note));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Reopen_same_db()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            var p = Path.Combine(dir, "u.db");
            string id;
            using (var db = UserData.Open(p))
            {
                id = db.Add(UserKind.Note, "syn", gen, 1, 1, "x", "");
            }
            // Reopening: records and device persisted.
            using var reopened = UserData.Open(p);
            var e = reopened.Entries(UserKind.Note);
            Assert.Single(e);
            Assert.Equal(id, e[0].Id);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Concurrent_reads_and_writes_from_many_threads_do_not_throw()
    {
        // F-new-2 (M2 r2): the search debounce timer touches history off the UI thread while
        // the UI thread reads and writes the same database — SqliteConnection is not
        // thread-safe, so every UserData method serializes on the instance monitor. The test
        // hammers one database from several threads with the access mix of the search screen
        // (history add + entries scan + meta write) and requires a clean finish.
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "ud-test-" + Path.GetRandomFileName());
        Directory.CreateDirectory(dir);
        try
        {
            var gen = BookCode.Create("GEN");
            using var db = UserData.Open(Path.Combine(dir, "u.db"));
            var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
            var threads = new List<Thread>();
            for (var t = 0; t < 4; t++)
            {
                var lane = t;
                threads.Add(new Thread(() =>
                {
                    try
                    {
                        for (var i = 0; i < 200; i++)
                        {
                            switch ((lane + i) % 4)
                            {
                                case 0: db.Add(UserKind.History, "search", BookCode.Create("SRH"), 0, 0, "hist:search", "q" + lane); break;
                                case 1: _ = db.Entries(UserKind.History); break;
                                case 2: db.MetaSet("settings", "{}" + i); break;
                                default: _ = db.MetaGet("settings"); break;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Enqueue(ex);
                    }
                }));
            }
            foreach (var thread in threads) thread.Start();
            foreach (var thread in threads) Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "a worker thread hung");
            Assert.True(errors.IsEmpty, errors.TryPeek(out var first) ? first.ToString() : "no details");
            Assert.True(db.Entries(UserKind.History).Count > 0);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}

