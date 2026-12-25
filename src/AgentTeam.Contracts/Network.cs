namespace AgentTeam.Contracts;

public static class NetworkRoutes
{
    public const string Base = "/api/v2";
    public const string Project = Base + "/projects/{projectId}";
    public const string Invitations = Project + "/invitations";
    public const string Sessions = Project + "/sessions";
    public const string Session = Sessions + "/{sessionId}";
    public const string Renew = Sessions + "/renew";
    public const string AdminRenew = Base + "/admin/renew";
}

public sealed record InvitationRequest(string Name, string Role, string Team);
public sealed record InvitationDto(string Invitation, DateTimeOffset ExpiresAt);
public sealed record SessionDto(string Id, string Scope, string Agent, DateTimeOffset ExpiresAt, DateTimeOffset? RevokedAt);
public sealed record RenewalDto(string Token, DateTimeOffset ExpiresAt);
