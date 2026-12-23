namespace AgentTeam.Contracts;

public sealed record CreateTeamRequest
{
    public required string Name { get; init; }
    public string? Lead { get; init; }
}

public sealed record TeamDto
{
    public required string Name { get; init; }
    public string? Lead { get; init; }
    public IReadOnlyList<AgentDto> Members { get; init; } = [];
    public required DateTimeOffset CreatedAt { get; init; }
}

public sealed record JoinRequest
{
    public string? Invitation { get; init; }
    public required string Name { get; init; }
    public required string Role { get; init; }
    public CliKind CliKind { get; init; } = CliKind.Other;
    public string? Team { get; init; }
}

/// <summary>A project member. Not sealed: <see cref="BoardAgentDto"/> extends it for the web board.</summary>
public record AgentDto
{
    public required string Name { get; init; }
    public required string Team { get; init; }
    /// <summary>Full address name@team.</summary>
    public required string Address { get; init; }
    public required string Role { get; init; }
    public required CliKind CliKind { get; init; }
    public required AgentStatus Status { get; init; }
    public required DateTimeOffset LastSeenAt { get; init; }
    public required DateTimeOffset JoinedAt { get; init; }
}

public sealed record JoinResponse(AgentDto Agent, string Token, bool Resumed);

public sealed record SetStatusRequest(AgentStatus Status);

/// <summary>Sets (or, with null, removes) the lead of an existing team.</summary>
public sealed record SetTeamLeadRequest(string? Lead);
