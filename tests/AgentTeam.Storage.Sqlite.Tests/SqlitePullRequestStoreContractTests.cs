using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Tests.RepositoryContracts;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>The pull request contract on a temporary SQLite file.</summary>
public sealed class SqlitePullRequestStoreContractTests : PullRequestStoreContractTests, IDisposable
{
    private readonly TempDataDir _dir = new();
    private SqliteTeamStore? _store;

    protected override ITeamStore CreateStore() => _store = new SqliteTeamStore(_dir.Path);

    public void Dispose()
    {
        _store?.Dispose();
        _dir.Dispose();
    }
}
