using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Task comments (task_comments table): append-only.</summary>
#pragma warning disable CS9113 // red step: implemented next
internal sealed class SqliteCommentRepository(SqliteDb db) : ICommentRepository
{
    public Task InsertAsync(TaskComment comment) => throw new NotImplementedException();

    public Task<IReadOnlyList<TaskComment>> ListAsync(string projectId, string taskId) => throw new NotImplementedException();
}
