using AgentTeam.Core.Abstractions;
using AgentTeam.Server;
using Microsoft.Extensions.DependencyInjection;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>The server uses SQLite in DataDir when the in-memory store is not requested.</summary>
public sealed class ServerStoreWiringTests : IDisposable
{
    private readonly TempDataDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Server_uses_sqlite_store_in_data_dir_and_disposes_it_on_shutdown()
    {
        var app = ServerHost.Build(new ServerOptions { DataDir = _dir.Path, Port = 0 });
        var store = app.Services.GetRequiredService<ITeamStore>();

        var sqlite = Assert.IsType<SqliteTeamStore>(store);
        Assert.Equal(_dir.DatabasePath, sqlite.DatabasePath);
        Assert.True(File.Exists(_dir.DatabasePath));

        await app.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.ReadAsync(s => s.Projects.ListAsync()));
    }

    [Fact]
    public async Task A_store_factory_replaces_sqlite()
    {
        // T-17: ServerOptions.Store instead of UseInMemoryStore; the in-memory store lives in tests/AgentTeam.TestSupport.
        var given = new AgentTeam.TestSupport.InMemoryTeamStore();
        var app = ServerHost.Build(new ServerOptions { DataDir = _dir.Path, Store = () => given, Port = 0 });

        Assert.Same(given, app.Services.GetRequiredService<ITeamStore>());
        Assert.False(File.Exists(_dir.DatabasePath));
        await app.DisposeAsync();
    }
}
