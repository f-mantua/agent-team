using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Risultato di `team status --json`.</summary>
public sealed record StatusResult(string Server, HealthDto Health, ProjectRef Project, string Agent, IReadOnlyList<TeamDto> Teams);
