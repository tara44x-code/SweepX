using Microsoft.Data.Sqlite;

namespace SweepX.Core;

/// <summary>
/// Clears Firefox browsing history inside places.sqlite while KEEPING bookmarks.
/// (places.sqlite holds both, so deleting the file would lose bookmarks.)
/// </summary>
public static class FirefoxHistory
{
    private static SqliteConnection Open(string db, bool write)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = db,
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        var c = new SqliteConnection(cs);
        c.Open();
        using var t = c.CreateCommand();
        t.CommandText = "PRAGMA busy_timeout = 3000;";
        t.ExecuteNonQuery();
        return c;
    }

    public static int CountVisits(string db)
    {
        if (!File.Exists(db)) return 0;
        try
        {
            using var c = Open(db, false);
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM moz_historyvisits";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        catch { return 0; }
    }

    /// <summary>Returns number of visits removed. Throws if the database is locked (browser open).</summary>
    public static int Clear(string db)
    {
        if (!File.Exists(db)) return 0;
        using var c = Open(db, true);
        int visits;
        using (var cnt = c.CreateCommand())
        {
            cnt.CommandText = "SELECT COUNT(*) FROM moz_historyvisits";
            visits = Convert.ToInt32(cnt.ExecuteScalar());
        }

        using (var tx = c.BeginTransaction())
        {
            Exec(c, tx, "DELETE FROM moz_historyvisits");
            TryExec(c, tx, "DELETE FROM moz_inputhistory");
            TryExec(c, tx, "DELETE FROM moz_places_metadata_search_queries");
            TryExec(c, tx, "DELETE FROM moz_places_metadata");

            // remove pages that are not bookmarked (and not used by a bookmark keyword)
            if (!TryExec(c, tx,
                    "DELETE FROM moz_places WHERE id NOT IN (SELECT fk FROM moz_bookmarks WHERE fk IS NOT NULL) " +
                    "AND id NOT IN (SELECT place_id FROM moz_keywords WHERE place_id IS NOT NULL)"))
            {
                Exec(c, tx, "DELETE FROM moz_places WHERE id NOT IN (SELECT fk FROM moz_bookmarks WHERE fk IS NOT NULL)");
            }

            TryExec(c, tx, "UPDATE moz_places SET visit_count = 0, last_visit_date = NULL");
            TryExec(c, tx, "DELETE FROM moz_origins WHERE id NOT IN (SELECT origin_id FROM moz_places WHERE origin_id IS NOT NULL)");
            tx.Commit();
        }
        TryExec(c, null, "VACUUM");
        return visits;
    }

    private static void Exec(SqliteConnection c, SqliteTransaction? tx, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static bool TryExec(SqliteConnection c, SqliteTransaction? tx, string sql)
    {
        try { Exec(c, tx, sql); return true; }
        catch (SqliteException) { return false; }
    }
}
