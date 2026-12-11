namespace AgentTeam.Cli.Runner;

public sealed class ProcessHost : IProcessHost
{
    public TimeSpan InterruptGrace { get; init; } = TimeSpan.FromSeconds(10);

    public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct) =>
        throw new NotImplementedException();

    public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct) => throw new NotImplementedException();

    public int StartDetached(CliInvocation invocation) => throw new NotImplementedException();
}
