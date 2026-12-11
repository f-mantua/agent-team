using AgentTeam.Cli.Runner;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// The real <see cref="ProcessHost"/> plus the test's variables on every process it starts (FakeCli log, script and PATH,
/// AGENT_TEAM_HOME): what the human's shell would give `team up`, `run-agent` and `attach`.
/// </summary>
internal sealed class EnvironmentHost(IProcessHost inner, IReadOnlyDictionary<string, string> extra) : IProcessHost
{
    public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct) =>
        inner.RunAsync(Add(invocation), onStdout, onStderr, ct);

    public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct) => inner.RunInteractiveAsync(Add(invocation), ct);

    public int StartDetached(CliInvocation invocation) => inner.StartDetached(Add(invocation));

    private CliInvocation Add(CliInvocation invocation)
    {
        var env = new Dictionary<string, string>(extra);
        foreach (var (key, value) in invocation.Environment)
        {
            env[key] = value;
        }

        return invocation with { Environment = env };
    }
}
