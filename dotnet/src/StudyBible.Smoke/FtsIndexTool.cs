using System;
using System.IO;
using Microsoft.Data.Sqlite;
using StudyBible.Core;
using StudyBible.Data;

// M5 test-index builder (dev tool, part of the Smoke harness): copies/unpacks a module
// and adds the embedded FTS5 table of docs/spec/05-module-format-v1.md. Never run against
// the production assets — always against a copy outside the repo.
public static class FtsIndexTool
{
    public static string Build(string source, string target)
    {
        ModuleReader.EnsureProvider();
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Sbz.Unpack(input, output);
            output.Flush(flushToDisk: true);
        }
        var sizeBefore = new FileInfo(target).Length;

        using var db = new SqliteConnection("Data Source=" + target);
        db.Open();
        using (var tx = db.BeginTransaction())
        {
            Exec(db, tx, "CREATE VIRTUAL TABLE fts USING fts5(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm, tokenize='unicode61')");
            using var read = db.CreateCommand();
            read.Transaction = tx;
            read.CommandText = "SELECT b.code, v.chapter, v.verse, v.text FROM verses v JOIN books b ON b.book_id = v.book_id";
            using var ins = db.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO fts VALUES($b, $c, $v, $n)";
            var pb = ins.Parameters.Add("$b", Microsoft.Data.Sqlite.SqliteType.Text);
            var pc = ins.Parameters.Add("$c", Microsoft.Data.Sqlite.SqliteType.Integer);
            var pv = ins.Parameters.Add("$v", Microsoft.Data.Sqlite.SqliteType.Integer);
            var pn = ins.Parameters.Add("$n", Microsoft.Data.Sqlite.SqliteType.Text);
            using var reader = read.ExecuteReader();
            long rows = 0;
            while (reader.Read())
            {
                pb.Value = reader.GetString(0);
                pc.Value = reader.GetInt64(1);
                pv.Value = reader.GetInt64(2);
                pn.Value = Normalize.ForSearch(TextTools.CollapseSpaces(reader.GetString(3)));
                ins.ExecuteNonQuery();
                rows++;
            }
            reader.Close();

            var features = Scalar(db, tx, "SELECT value FROM meta WHERE key='features'") as string ?? string.Empty;
            var parts = features.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var hasFts = false;
            foreach (var p in parts)
            {
                if (p == "fts") { hasFts = true; }
            }
            if (!hasFts)
            {
                var merged = features.Length == 0 ? "fts" : features + ",fts";
                Exec(db, tx, "INSERT OR REPLACE INTO meta VALUES('features', $v)", ("$v", merged));
            }
            Exec(db, tx, "INSERT OR REPLACE INTO meta VALUES('norm_version', $v)", ("$v", SearchQuery.NormVersion));
            tx.Commit();
            var sizeAfter = new FileInfo(target).Length;
            return $"mkfts: rows={rows} norm_version={SearchQuery.NormVersion} size {sizeBefore} -> {sizeAfter} bytes (fts overhead {sizeAfter - sizeBefore})";
        }
    }

    private static void Exec(SqliteConnection db, SqliteTransaction tx, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection db, SqliteTransaction tx, string sql)
    {
        using var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
