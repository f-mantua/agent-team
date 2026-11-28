using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite;

/// <summary>Apre connessioni al file del database con i PRAGMA di research.md R6.</summary>
internal sealed class SqliteConnectionFactory(string databasePath)
{
    private readonly string _connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = databasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Pooling = true,
    }.ToString();

    public string DatabasePath { get; } = databasePath;

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            // foreign_keys e busy_timeout valgono per connessione; journal_mode=WAL è persistente nel file.
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            cmd.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void EnableWal(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode = WAL;";
        var mode = (string?)cmd.ExecuteScalar();
        if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Impossibile attivare la modalità WAL su '{DatabasePath}' (modalità: {mode}).");
        }
    }

    /// <summary>Chiude le connessioni in pool verso questo file (rilascia il file e i file -wal/-shm).</summary>
    public void ClearPool()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }
}
