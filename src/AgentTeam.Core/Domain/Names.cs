using System.Text.RegularExpressions;
using AgentTeam.Contracts;

namespace AgentTeam.Core.Domain;

/// <summary>Regole sui nomi (docs/protocol/v1.md §2, data-model.md Project.name, Team.name, Agent.name, Agent.role).</summary>
public static partial class Names
{
    public const string HumanAgent = "human";
    public const string DefaultTeam = "default";

    private static readonly HashSet<string> Reserved = ["all", "human", "lead"];
    private static readonly HashSet<string> BuiltInRoles = [Roles.Lead, Roles.Dev, Roles.Tester, Roles.Reviewer];

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,62}$")]
    private static partial Regex ProjectOrTeamRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$")]
    private static partial Regex AgentRegex();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")]
    private static partial Regex RoleRegex();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,80}$")]
    private static partial Regex ThreadRegex();

    public static bool IsReserved(string name) => Reserved.Contains(name);

    public static bool IsValidAgentSegment(string name) => AgentRegex().IsMatch(name);

    public static bool IsValidTeamSegment(string name) => ProjectOrTeamRegex().IsMatch(name);

    public static void ValidateProject(string name)
    {
        if (!ProjectOrTeamRegex().IsMatch(name ?? ""))
        {
            throw TeamException.Validation(
                $"Nome progetto non valido: '{name}'. Usa 2-63 caratteri minuscoli, cifre o '-'.", ("field", "name"));
        }
    }

    public static void ValidateTeam(string name)
    {
        if (!ProjectOrTeamRegex().IsMatch(name ?? ""))
        {
            throw TeamException.Validation(
                $"Nome team non valido: '{name}'. Usa 2-63 caratteri minuscoli, cifre o '-'.", ("field", "team"));
        }
        ThrowIfReserved(name!, "team");
    }

    public static void ValidateAgent(string name)
    {
        if (!AgentRegex().IsMatch(name ?? ""))
        {
            throw TeamException.Validation(
                $"Nome agente non valido: '{name}'. Usa 1-63 caratteri minuscoli, cifre o '-'.", ("field", "name"));
        }
        ThrowIfReserved(name!, "agente");
    }

    public static void ValidateRole(string role)
    {
        if (role == Roles.Human)
        {
            throw TeamException.Of(ErrorCodes.ReservedName, "Il ruolo 'human' è riservato all'umano.", ("field", "role"));
        }
        if (!BuiltInRoles.Contains(role) && !RoleRegex().IsMatch(role ?? ""))
        {
            throw TeamException.Validation(
                $"Ruolo non valido: '{role}'. Usa lead, dev, tester, reviewer o un nome minuscolo.", ("field", "role"));
        }
    }

    public static void ValidateThread(string thread)
    {
        if (!ThreadRegex().IsMatch(thread ?? ""))
        {
            throw TeamException.Validation(
                $"Thread non valido: '{thread}'. Usa 1-80 caratteri tra lettere, cifre, '.', '_' e '-'.", ("field", "thread"));
        }
    }

    private static void ThrowIfReserved(string name, string what)
    {
        if (IsReserved(name))
        {
            throw TeamException.Of(ErrorCodes.ReservedName,
                $"'{name}' è un nome riservato e non può essere usato per un {what}.", ("name", name));
        }
    }
}
