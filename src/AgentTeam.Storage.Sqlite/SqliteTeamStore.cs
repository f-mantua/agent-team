using AgentTeam.Core.Abstractions;
using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite;

/// <summary>
/// <see cref="ITeamStore"/> su SQLite (research.md R6): file &lt;dataDir&gt;/team.db in modalità WAL,
/// una connessione di scrittura serializzata e letture concorrenti su connessioni separate.
/// </summary>
public sealed class SqliteTeamStore : ITeamStore, IAsyncDisposable, IDisposable
{
    public const string DatabaseFileName = "team.db";

    private readonly SqliteConnectionFactory _factory;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SqliteConnection _writer;
    private bool _disposed;

    public SqliteTeamStore(string dataDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDir);
        Directory.CreateDirectory(dataDir);
        _factory = new SqliteConnectionFactory(Path.Combine(Path.GetFullPath(dataDir), DatabaseFileName));
        _writer = _factory.Open();
        try
        {
            _factory.EnableWal(_writer);
            MigrationRunner.Apply(_writer);
        }
        catch
        {
            _writer.Dispose();
            _factory.ClearPool();
            throw;
        }
    }

    public string DatabasePath => _factory.DatabasePath;

    public Task<T> ReadAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<T> WriteAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _writer.Dispose();
        _factory.ClearPool();
        _writeLock.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
