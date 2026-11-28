namespace AgentTeam.Contracts;

public sealed record HealthDto(string Status, string Version, string ProtocolVersion);

public sealed record BoardConfigDto
{
    public BoardProvider Provider { get; init; } = BoardProvider.Local;
    public Dictionary<string, string>? Settings { get; init; }
}

public sealed record InitProjectRequest
{
    public required string Name { get; init; }
    public string? RootPath { get; init; }
    public BoardConfigDto? Board { get; init; }
}

public sealed record ProjectDto
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string? RootPath { get; init; }
    public required BoardConfigDto Board { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
}

public sealed record InitProjectResponse(ProjectDto Project, string HumanToken);
