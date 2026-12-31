using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>Reads and changes a test's database without the store (`using static`).</summary>
internal static class RawSql
{
    public static SqliteConnection OpenRaw(TempDataDir dir)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dir.DatabasePath, ForeignKeys = true, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    public static void Exec(SqliteConnection c, string sql, params (string Name, object Value)[] parameters)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }
        cmd.ExecuteNonQuery();
    }

    /// <summary>How SQLite would run <paramref name="sql"/>, one text per step.</summary>
    public static List<string> QueryPlan(SqliteConnection c, string sql, params string[] parameters)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach (var name in parameters)
        {
            cmd.Parameters.AddWithValue(name, "");
        }
        using var r = cmd.ExecuteReader();
        var steps = new List<string>();
        while (r.Read())
        {
            steps.Add(r.GetString(r.GetOrdinal("detail")));
        }
        return steps;
    }

    /// <summary>The first column of every row, as text.</summary>
    public static List<string> Strings(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read())
        {
            list.Add(Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture)!);
        }
        return list;
    }
}
