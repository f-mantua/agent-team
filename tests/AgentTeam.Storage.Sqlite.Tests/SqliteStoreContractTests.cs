using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Tests.RepositoryContracts;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>Suite di contratto di ITeamStore (T020) contro SQLite su file temporaneo.</summary>
public sealed class SqliteStoreContractTests : StoreContractTests, IDisposable
{
    private readonly TempDataDir _dir = new();
    private readonly List<SqliteTeamStore> _stores = [];

    protected override ITeamStore CreateStore()
    {
        var store = new SqliteTeamStore(Path.Combine(_dir.Path, _stores.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        _stores.Add(store);
        return store;
    }

    public void Dispose()
    {
        foreach (var store in _stores)
        {
            store.Dispose();
        }
        _dir.Dispose();
    }
}
