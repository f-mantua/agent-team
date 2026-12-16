using System.Text.RegularExpressions;
using AgentTeam.Contracts;

namespace AgentTeam.Core.Domain;

/// <summary>Naming rules (docs/protocol/v1.md §2, data-model.md Project.name, Team.name, Agent.name, Agent.role).</summary>
public static partial class Names
{
    public const string HumanAgent = "human";
    public const string DefaultTeam = "default";

    private static readonly HashSet<string> Reserved = ["all", "human", "lead"];
    private static readonly HashSet<string> BuiltInRoles = [Roles.Lead, Roles.Dev, Roles.Tester, Roles.Reviewer];

    // \z, not $: in .NET `$` also matches before a final "\n", so "dev-1\n" would pass (T-18, protocol §2).
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{1,62}\z")]
    private static partial Regex ProjectOrTeamRegex();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,62}\z")]
    private static partial Regex AgentRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,31}\z")]
    private static partial Regex RoleRegex();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,80}\z")]
    private static partial Regex ThreadRegex();

    public static bool IsReserved(string name) => Reserved.Contains(name);

    public static bool IsValidAgentSegment(string name) => AgentRegex().IsMatch(name);

    public static bool IsValidTeamSegment(string name) => ProjectOrTeamRegex().IsMatch(name);

    public static void ValidateProject(string name)
    {
        if (!ProjectOrTeamRegex().IsMatch(name ?? ""))
        {
            throw TeamException.Validation(
                $"Invalid project name: '{name}'. Use 2-63 lowercase letters, digits or '-'.", ("field", "name"));
        }
    }

    public static void ValidateTeam(string name)
    {
        if (!ProjectOrTeamRegex().IsMatch(name ?? ""))
        {
            throw TeamException.Validation(
                $"Invalid team name: '{name}'. Use 2-63 lowercase letters, digits or '-'.", ("field", "team"));
        }
        ThrowIfReserved(name!, "a team");
    }

    public static void ValidateAgent(string name)
    {
        if (!AgentRegex().IsMatch(name ?? ""))
        {
            throw TeamException.Validation(
                $"Invalid agent name: '{name}'. Use 1-63 lowercase letters, digits or '-'.", ("field", "name"));
        }
        ThrowIfReserved(name!, "an agent");
    }

    public static void ValidateRole(string role)
    {
        if (role == Roles.Human)
        {
            throw TeamException.Of(ErrorCodes.ReservedName, "The 'human' role is reserved for the human.", ("field", "role"));
        }
        if (!BuiltInRoles.Contains(role) && !RoleRegex().IsMatch(role ?? ""))
        {
            throw TeamException.Validation(
                $"Invalid role: '{role}'. Use lead, dev, tester, reviewer or a lowercase name.", ("field", "role"));
        }
    }

    public static void ValidateThread(string thread)
    {
        if (!ThreadRegex().IsMatch(thread ?? ""))
        {
            throw TeamException.Validation(
                $"Invalid thread: '{thread}'. Use 1-80 characters among letters, digits, '.', '_' and '-'.", ("field", "thread"));
        }
    }

    private static void ThrowIfReserved(string name, string what)
    {
        if (IsReserved(name))
        {
            throw TeamException.Of(ErrorCodes.ReservedName,
                $"'{name}' is a reserved name and cannot be used as {what} name.", ("name", name));
        }
    }
}
