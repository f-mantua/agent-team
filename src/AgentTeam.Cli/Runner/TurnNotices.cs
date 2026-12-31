using System.Text.Json;
using AgentTeam.Cli.Client;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// What the human answered in the agent's place, told in a turn that starts anyway (specs/012-answer-for-agent). Told means
/// that the turn ended with success: after any other end the next turn tells it again.
/// </summary>
sealed class TurnNotices(string projectId)
{
    /// <summary>The notices of the turn being prepared or running.</summary>
    public IReadOnlyList<MessageDto> Current { get; private set; } = [];

    /// <summary>Asked again before every turn. An older server has none; a failing one costs the notices, not the turn.</summary>
    public async Task LoadAsync(TeamApiClient api, CancellationToken ct)
    {
        try
        {
            Current = await api.NoticesAsync(projectId, ct);
        }
        catch (Exception ex) when (ex is CliException or JsonException) // JsonException: a proxy that answers 200 with a page
        {
            Current = [];
        }
    }

    public async Task AcknowledgeAsync(TeamApiClient api, CancellationToken ct)
    {
        if (Current.Count == 0)
        {
            return;
        }
        try
        {
            await api.AckAsync(projectId, [.. Current.Select(m => m.Id)], ct);
        }
        catch (CliException)
        {
            // Told twice is better than failing a turn that worked.
        }
    }
}
