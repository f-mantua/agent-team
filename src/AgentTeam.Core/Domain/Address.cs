namespace AgentTeam.Core.Domain;

public enum AddressKind { Agent, Team, TeamLead, Human, All }

/// <summary>
/// A recipient address (docs/protocol/v1.md §4): name | name@team | @team | lead@team | human | @all.
/// </summary>
public sealed record Address(AddressKind Kind, string? Name, string? Team)
{
    public bool IsBroadcast => Kind is AddressKind.Team or AddressKind.All;

    public static Address Parse(string? raw)
    {
        var value = (raw ?? "").Trim().ToLowerInvariant();
        if (value == "@all")
        {
            return new Address(AddressKind.All, null, null);
        }
        if (value == Names.HumanAgent)
        {
            return new Address(AddressKind.Human, null, null);
        }
        if (value.StartsWith('@'))
        {
            var team = value[1..];
            return Names.IsValidTeamSegment(team) ? new Address(AddressKind.Team, null, team) : throw Invalid(raw);
        }

        var parts = value.Split('@');
        if (parts.Length == 1)
        {
            var name = parts[0];
            if (!Names.IsValidAgentSegment(name) || Names.IsReserved(name))
            {
                throw Invalid(raw);
            }
            return new Address(AddressKind.Agent, name, null);
        }
        if (parts.Length == 2 && Names.IsValidTeamSegment(parts[1]))
        {
            if (parts[0] == "lead")
            {
                return new Address(AddressKind.TeamLead, null, parts[1]);
            }
            if (parts[0] == Names.HumanAgent)
            {
                return new Address(AddressKind.Human, null, null);
            }
            if (Names.IsValidAgentSegment(parts[0]) && !Names.IsReserved(parts[0]))
            {
                return new Address(AddressKind.Agent, parts[0], parts[1]);
            }
        }
        throw Invalid(raw);
    }

    /// <summary>As <see cref="Parse"/>, false instead of a validation_error (e.g. a message's <c>from</c>).</summary>
    public static bool TryParse(string? raw, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Address? address)
    {
        try
        {
            address = Parse(raw);
            return true;
        }
        catch (TeamException)
        {
            address = null;
            return false;
        }
    }

    public override string ToString() => Kind switch
    {
        AddressKind.All => "@all",
        AddressKind.Human => Names.HumanAgent,
        AddressKind.Team => "@" + Team,
        AddressKind.TeamLead => "lead@" + Team,
        _ => Team is null ? Name! : $"{Name}@{Team}",
    };

    private static TeamException Invalid(string? raw) => TeamException.Validation(
        $"Invalid address: '{raw}'. Use name, name@team, @team, lead@team, human or @all.", ("address", raw));
}
