using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core;

public interface IAdmissionRepository
{
    Task SetAdminAsync(string hash, DateTimeOffset expires);
    Task<bool> IsAdminAsync(string hash, DateTimeOffset now);
    Task AddInviteAsync(string project, string hash, InvitationRequest binding, DateTimeOffset expires);
    Task InvalidateInvitesAsync(string project, DateTimeOffset now);
    Task<bool> ConsumeAsync(string project, string hash, InvitationRequest binding, DateTimeOffset now);
    Task<bool> HasSessionAsync(string project, string name, DateTimeOffset now);
}

public sealed class AdmissionService(ITeamStore store, ITokenService tokens, TimeProvider time)
{
    // Serialize bootstrap with credential rotation. A failed publish rolls back the database.
    // After a crash, never adopt an unverified file as the instance credential.
    public Task BootstrapAsync(Func<string?> read, Action<string> publish, CancellationToken ct) =>
        store.WriteAsync(async s =>
        {
            var now = time.GetUtcNow();
            var existing = read();
            if (existing != null && await s.Admission.IsAdminAsync(tokens.Hash(existing), now)) return 0;
            var secret = tokens.NewToken();
            await s.Admission.SetAdminAsync(tokens.Hash(secret), now.AddDays(30));
            publish(secret);
            if (read() != secret) throw new IOException("Could not verify private administrator files.");
            return 0;
        }, ct);

    public async Task RequireAdminAsync(string? secret, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(secret) || !await store.ReadAsync(s =>
            s.Admission.IsAdminAsync(tokens.Hash(secret), time.GetUtcNow()), ct))
            throw TeamException.Of(ErrorCodes.Unauthorized, "Instance administration requires a valid admin token.");
    }

    /// <summary>
    /// Offline owner recovery (contracts/network.md): replaces every credential of the project's human, board links
    /// included, with a new one. Only for a caller with the data folder and the server stopped, never a network adapter.
    /// <paramref name="persist"/> stores the new secret before the commit: if it fails, nothing changes.
    /// </summary>
    public Task<(string Project, DateTimeOffset ExpiresAt)> ResetHumanAsync(string project, Action<string, string> persist, CancellationToken ct) =>
        store.WriteAsync(async s =>
        {
            var found = await s.Projects.GetAsync(project) ?? await s.Projects.FindByNameAsync(project)
                ?? throw TeamException.NotFound(ErrorCodes.ProjectNotFound, $"Project '{project}' is not in this data folder.");
            var now = time.GetUtcNow();
            var expires = now.AddDays(30);
            var secret = tokens.NewToken();
            await s.Agents.RevokeTokensAsync(found.Id, Names.HumanAgent, now);
            await s.Admission.InvalidateInvitesAsync(found.Id, now);
            await s.Agents.AddTokenAsync(found.Id, Names.HumanAgent, tokens.Hash(secret), now, TokenKind.Session, expires);
            persist(found.Id, secret);
            return (found.Id, expires);
        }, ct);

    public async Task<InvitationDto> InviteAsync(Agent human, InvitationRequest request, CancellationToken ct)
    {
        if (!human.IsHuman) throw TeamException.Of(ErrorCodes.HumanOnly, "Only the human may invite agents.");
        Names.ValidateAgent(request.Name);
        Names.ValidateRole(request.Role);
        Names.ValidateTeam(request.Team);
        var secret = tokens.NewToken();
        return await store.WriteAsync(async s =>
        {
            var now = time.GetUtcNow();
            var expires = now.AddMinutes(10);
            if (await s.Teams.GetAsync(human.ProjectId, request.Team) is null)
                throw TeamException.Of(ErrorCodes.TeamNotFound, "Unknown team.");
            var existing = await s.Agents.GetAsync(human.ProjectId, request.Name);
            if (existing != null && (existing.Role != request.Role || existing.Team != request.Team ||
                await s.Admission.HasSessionAsync(human.ProjectId, request.Name, now)))
                throw TeamException.Conflict(ErrorCodes.AgentNameConflict, "Revoke existing sessions before recovering this identity.");
            await s.Admission.AddInviteAsync(human.ProjectId, tokens.Hash(secret), request, expires);
            return new InvitationDto(secret, expires);
        }, ct);
    }

    internal static async Task CheckJoinAsync(IStoreSession s, string project, InvitationRequest binding,
        string? inviteHash, string? bearerHash, DateTimeOffset now)
    {
        if (inviteHash != null && bearerHash == null &&
            !await s.Admission.HasSessionAsync(project, binding.Name, now) &&
            await s.Admission.ConsumeAsync(project, inviteHash, binding, now)) return;
        if (inviteHash == null && bearerHash != null &&
            await s.Agents.FindByTokenHashAsync(project, bearerHash) is { Kind: TokenKind.Session } match &&
            match.Agent.Name == binding.Name && match.Agent.Team == binding.Team && match.Agent.Role == binding.Role &&
            !match.Agent.IsHuman && match.Agent.LeftAt == null && (match.ExpiresAt == null || match.ExpiresAt > now)) return;
        throw TeamException.Of(ErrorCodes.Unauthorized, "A matching invitation or current agent session is required.");
    }
}
