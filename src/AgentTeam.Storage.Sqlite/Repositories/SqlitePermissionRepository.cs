using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>010: permission requests. The columns are what is searched; the record itself is one JSON value.</summary>
internal sealed class SqlitePermissionRepository(SqliteDb db) : IPermissionRepository
{
    public Task InsertAsync(Permission permission) => throw new NotImplementedException(db.ToString());

    public Task UpdateAsync(Permission permission) => throw new NotImplementedException();

    public Task<Permission?> GetAsync(string projectId, string id) => throw new NotImplementedException();

    public Task<IReadOnlyList<Permission>> ListAsync(string projectId, bool openOnly, string? team, string? agent, int limit) =>
        throw new NotImplementedException();

    public Task<IReadOnlyList<Permission>> ListOpenAsync() => throw new NotImplementedException();
}
