namespace AgentTeam.Cli.Runner;

/// <summary>The CLI adapters, by <see cref="AgentSpec.Cli"/> (contracts/adapters.md).</summary>
public static class Adapters
{
    public static IReadOnlyList<ICliAdapter> All { get; } = [new ClaudeAdapter(), new CopilotAdapter(), new CodexAdapter()];

    private static readonly IReadOnlyDictionary<string, ICliAdapter> ById =
        All.ToDictionary(adapter => adapter.Descriptor.Id, StringComparer.Ordinal);

    /// <summary>The adapter for <paramref name="cli"/> (`claude`, `copilot`, `codex`), or null when there is none.</summary>
    public static ICliAdapter? Find(string cli) => cli is null ? null : ById.GetValueOrDefault(cli);
}
