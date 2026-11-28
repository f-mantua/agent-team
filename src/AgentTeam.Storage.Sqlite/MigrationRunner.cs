using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite;

/// <summary>
/// Applica all'avvio le migrazioni embedded (Migrations/NNNN_nome.sql) non ancora registrate in
/// schema_migrations, in un'unica transazione. Idempotente.
/// </summary>
public static class MigrationRunner
{
    private const string ResourcePrefix = "AgentTeam.Storage.Sqlite.Migrations.";

    /// <summary>Migrazioni disponibili in ordine di versione.</summary>
    public static IReadOnlyList<(int Version, string Sql)> Available { get; } = Load();

    /// <summary>Restituisce il numero di migrazioni applicate ora.</summary>
    public static int Apply(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        // Transazione IMMEDIATE: due processi avviati insieme non applicano due volte la stessa migrazione.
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
