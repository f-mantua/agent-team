using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>Turns the addresses of a message into recipient agent names, applying the broadcast rules (docs/protocol/v1.md §4).</summary>
internal static class AddressResolver
{
    /// <summary>Resolves addresses into agent names (docs/protocol/v1.md §4).</summary>
    public static async Task<IReadOnlyList<string>> ResolveAsync(IStoreSession s, Agent caller, IReadOnlyList<Address> addresses,
        Dictionary<string, Agent> agents)
    {
        var result = new List<string>();
        var missing = new List<string>();
        var canBroadcastAnywhere = caller.IsHuman || caller.Role == Roles.Lead;

        foreach (var address in addresses)
        {
            switch (address.Kind)
            {
                case AddressKind.Human:
                    result.Add(Names.HumanAgent);
                    break;
                case AddressKind.Agent:
                    if (agents.TryGetValue(address.Name!, out var a) && !a.IsHuman && (address.Team is null || a.Team == address.Team))
                    {
                        result.Add(a.Name);
                    }
                    else
                    {
                        missing.Add(address.ToString());
                    }
                    break;
                case AddressKind.TeamLead:
                    var leadTeam = await s.Teams.GetAsync(caller.ProjectId, address.Team!);
                    if (leadTeam?.Lead is { } lead && agents.ContainsKey(lead))
                    {
                        result.Add(lead);
                    }
                    else
                    {
                        missing.Add(address.ToString());
                    }
                    break;
                case AddressKind.Team:
                    var team = await s.Teams.GetAsync(caller.ProjectId, address.Team!);
                    if (team is null)
                    {
                        missing.Add(address.ToString());
                        break;
                    }
                    if (team.Name != caller.Team && !canBroadcastAnywhere)
                    {
                        throw Forbidden(address);
                    }
                    result.AddRange(agents.Values.Where(x => x.Team == team.Name && IsBroadcastTarget(x, caller)).Select(x => x.Name));
                    break;
                case AddressKind.All:
                    if (!canBroadcastAnywhere)
                    {
                        throw Forbidden(address);
                    }
                    result.AddRange(agents.Values.Where(x => IsBroadcastTarget(x, caller)).Select(x => x.Name));
                    break;
            }
        }

        if (missing.Count > 0)
        {
            throw TeamException.NotFound(ErrorCodes.RecipientNotFound,
                $"Recipients not found: {string.Join(", ", missing)}.",
                ("addresses", new System.Text.Json.Nodes.JsonArray([.. missing.Select(m => (System.Text.Json.Nodes.JsonNode?)m)])));
        }
        var distinct = result.Distinct().ToList();
        if (distinct.Count == 0)
        {
            throw TeamException.Validation("No recipients: the message would reach no one.", ("field", "to"));
        }
        return distinct;
    }

    // Broadcasts reach active agents, not the sender and not the human (who sees everything via team watch).
    private static bool IsBroadcastTarget(Agent x, Agent caller) => !x.IsHuman && x.Name != caller.Name && x.LeftAt is null;

    private static TeamException Forbidden(Address address) => TeamException.Of(ErrorCodes.BroadcastForbidden,
        $"You cannot write to '{address}': you can write to your own team; for other teams or for everyone, write to your lead or to 'human'.",
        ("address", address.ToString()));
}
