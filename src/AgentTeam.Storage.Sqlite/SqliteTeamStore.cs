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

    /// <summary>Lettura su una connessione dedicata, in transazione differita (snapshot coerente in WAL).</summary>
    public async Task<T> ReadAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        await using var connection = _factory.Open();
        await using var tx = connection.BeginTransaction(deferred: true);
        var result = await work(new SqliteStoreSession(new SqliteDb(connection, tx)));
        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>Scrittura serializzata: una transazione IMMEDIATE sulla connessione di scrittura, annullata se il delegato lancia.</summary>
    public async Task<T> WriteAsync<T>(Func<IStoreSession, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _writeLock.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await using var tx = _writer.BeginTransaction(deferred: false);
            T result;
            try
            {
                result = await work(new SqliteStoreSession(new SqliteDb(_writer, tx)));
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                throw;
            }
            await tx.CommitAsync(CancellationToken.None);
            return result;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        // Attende l'eventuale scrittura in corso; il semaforo non viene distrutto per non rompere chi è in coda.
        _writeLock.Wait();
        try
        {
            _writer.Dispose();
            _factory.ClearPool();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
