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
    public async Task In_memory_option_still_uses_the_in_memory_store()
    {
        var app = ServerHost.Build(new ServerOptions { DataDir = _dir.Path, UseInMemoryStore = true, Port = 0 });

        Assert.IsNotType<SqliteTeamStore>(app.Services.GetRequiredService<ITeamStore>());
        Assert.False(File.Exists(_dir.DatabasePath));
        await app.DisposeAsync();
    }
}
