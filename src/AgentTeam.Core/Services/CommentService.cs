using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Task comments (specs/002-web-board/data-model.md TaskComment, "Comment delivery").</summary>
public sealed class CommentService
{
    public Task<TaskCommentDto> AddAsync(Agent caller, string task, AddCommentRequest request, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<IReadOnlyList<TaskCommentDto>> ListAsync(Agent caller, string task, CancellationToken ct = default) =>
        throw new NotImplementedException();
}
