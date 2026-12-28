using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>010: permission requests that a lead may answer (specs/010-permission-delegation/data-model.md).</summary>
public sealed class PermissionService
{
    public Task<PermissionDto> CreateAsync(Agent caller, CreatePermissionRequest request, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<PermissionDto> GetAsync(Agent caller, string id, CancellationToken ct = default) => throw new NotImplementedException();

    public Task<IReadOnlyList<PermissionDto>> ListAsync(Agent caller, bool openOnly = true, int limit = 50, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<PermissionDto> AnswerAsync(Agent caller, string id, PermissionVerdict verdict, string? reason, CancellationToken ct = default) =>
        throw new NotImplementedException();

    public Task<PermissionDto> CancelAsync(Agent caller, string id, CancellationToken ct = default) => throw new NotImplementedException();

    public Task<int> SweepAsync(CancellationToken ct = default) => throw new NotImplementedException();
}
