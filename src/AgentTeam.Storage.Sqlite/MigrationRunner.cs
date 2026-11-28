using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite;

/// <summary>
/// At startup, applies the embedded migrations (Migrations/NNNN_name.sql) not yet recorded in
/// schema_migrations, in a single transaction. Idempotent.
/// </summary>
public static class MigrationRunner
{
    private const string ResourcePrefix = "AgentTeam.Storage.Sqlite.Migrations.";

    /// <summary>Available migrations, in version order.</summary>
    public static IReadOnlyList<(int Version, string Sql)> Available { get; } = Load();

    /// <summary>Returns the number of migrations applied now.</summary>
    public static int Apply(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        // IMMEDIATE transaction: two processes started together do not apply the same migration twice.
        using var tx = connection.BeginTransaction(deferred: false);
        Execute(connection, tx, """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version    INTEGER NOT NULL PRIMARY KEY,
                applied_at TEXT NOT NULL
            );
            """);

        var applied = new HashSet<int>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT version FROM schema_migrations";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                applied.Add(reader.GetInt32(0));
            }
        }

        var count = 0;
        foreach (var (version, sql) in Available.Where(m => !applied.Contains(m.Version)))
        {
            Execute(connection, tx, sql);
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO schema_migrations(version, applied_at) VALUES ($v, $at)";
            cmd.Parameters.AddWithValue("$v", version);
            cmd.Parameters.AddWithValue("$at", SqliteValues.Date(DateTimeOffset.UtcNow));
            cmd.ExecuteNonQuery();
            count++;
        }

        tx.Commit();
        return count;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction tx, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static List<(int, string)> Load()
    {
        var assembly = typeof(MigrationRunner).Assembly;
        var list = new List<(int, string)>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)))
        {
            var file = name[ResourcePrefix.Length..];
            var digits = new string([.. file.TakeWhile(char.IsAsciiDigit)]);
            if (digits.Length == 0)
            {
                throw new InvalidOperationException($"Migration resource '{name}' has no numeric version prefix.");
            }
            list.Add((int.Parse(digits, CultureInfo.InvariantCulture), Read(assembly, name)));
        }
        return [.. list.OrderBy(m => m.Item1)];
    }

    private static string Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Migration resource '{name}' not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
