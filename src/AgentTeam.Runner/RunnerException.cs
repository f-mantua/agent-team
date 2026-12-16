using System.Text.Json.Nodes;

namespace AgentTeam.Runner;

/// <summary>
/// An error of the runner files with a stable code (contracts/errors.md), e.g. validation_error for an unreadable
/// state.json. T-17: AgentTeam.Runner does not know the CLI; the CLI shows it as it shows its own errors.
/// </summary>
public sealed class RunnerException(string code, string message, JsonObject? details = null) : Exception(message)
{
    public string Code { get; } = code;
    public JsonObject? Details { get; } = details;
}
