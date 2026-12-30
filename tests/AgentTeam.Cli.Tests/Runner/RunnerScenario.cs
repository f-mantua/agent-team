using System.Collections.Concurrent;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// Shared setup of the runner tests: the real <see cref="RunnerLoop"/> and CLI adapter of be-dev on an in-process server; only
/// the CLI process is scripted. The clock is the system's unless the test sets a <see cref="SteppedClock"/>.
/// </summary>
public abstract class RunnerScenario(ICliAdapter adapter, AgentSpec spec) : IAsyncLifetime
{
    protected const string Server = "http://127.0.0.1:5199";

    /// <summary>The spec's waits scaled down, for tests on the system clock.</summary>
    protected static readonly RunnerTimings Fast = new()
    {
        TurnBackoff = [TimeSpan.FromMilliseconds(50)],
        ServerBackoff = [TimeSpan.FromMilliseconds(50)],
        Poll = TimeSpan.FromMilliseconds(10),
        WaitPerCall = TimeSpan.FromSeconds(1),
    };

    /// <summary>The spec's waits, for tests on a <see cref="SteppedClock"/>: periodic checks never cut a wait into pieces.</summary>
    protected static readonly RunnerTimings Stepped = new()
    {
        Poll = SteppedClock.Never,
        Heartbeat = SteppedClock.Never,
        TurnTimeoutUnit = SteppedClock.Never,
        AttachYield = TimeSpan.Zero,
    };

    protected CliHarness h = null!;
    protected string projectId = "";
    protected RunnerFiles files = null!;
    protected Task<RunnerExit>? run;
    private CancellationTokenSource cts = new();

    protected ScriptedProcessHost Host { get; } = new();
    protected AgentSpec Spec { get; } = spec;
    protected SteppedClock? Clock { get; init; }

    protected RunnerState State => files.ReadState()!;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        projectId = await h.SetupProjectAsync();
        await h.JoinAsync(Spec.Name);
        files = RunnerFiles.For(h.Dirs.DataDir, projectId, Spec.Name);
    }

    public async ValueTask DisposeAsync()
    {
        if (run is { IsCompleted: false })
        {
            if (Clock is null)
            {
                files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
                await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
            }
            await ShutDownAsync();
        }
        cts.Dispose();
        await h.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Ctrl+C on `team run-agent`: the runner ends at once, wherever it is; <see cref="Start"/> can follow.</summary>
    protected async Task ShutDownAsync()
    {
        await cts.CancelAsync();
        await run!.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Dispose();
        cts = new CancellationTokenSource();
    }

    protected void Start(RunnerTimings? timings = null, AgentSpec? spec = null, Func<CancellationToken, Task<TeamApiClient>>? connect = null)
    {
        var loop = new RunnerLoop(new RunnerLoopOptions
        {
            Files = files,
            Agent = new RunnerAgent(projectId, Server, spec ?? Spec),
            Adapter = adapter,
            Host = Host,
            Connect = connect ?? (_ => Task.FromResult(Api(Spec.Name))),
            TeamExecutable = "/opt/team/team",
            CliExecutable = "/usr/bin/" + Spec.Cli,
            Time = Clock ?? TimeProvider.System,
            Timings = timings ?? Fast,
        });
        var ct = cts.Token;
        run = Task.Run(() => loop.RunAsync(ct));
    }

    protected TeamApiClient Api(string agent)
    {
        var env = h.Environment();
        return TeamApiClient.Create(env with { HttpHandler = Through(env.HttpHandler!) }, Server,
            new CredentialStore(h.Dirs.DataDir).Get(projectId, agent));
    }

    /// <summary>Where a test can put faults between the runner and the server.</summary>
    protected virtual HttpMessageHandler Through(HttpMessageHandler server) => server;

    protected async Task SendAsync(string body)
    {
        var res = await h.RunAsync("send", Spec.Name, body);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    protected Task WaitingAsync() => Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

    protected static async Task Eventually(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }
}

/// <summary>A CLI process that does what the test says; records every start.</summary>
public sealed class ScriptedProcessHost : IProcessHost
{
    public ConcurrentQueue<CliInvocation> Turns { get; } = new();

    /// <summary>The turn: invocation, stdout, stderr, cancellation; returns the exit code.</summary>
    public Func<CliInvocation, Action<string>, Action<string>, CancellationToken, Task<int>> Turn { get; set; } =
        (_, _, _, _) => Task.FromResult(0);

    public async Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct)
    {
        Turns.Enqueue(invocation);
        try
        {
            return new ProcessResult(await Turn(invocation, onStdout, onStderr, ct), false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new ProcessResult(130, true);
        }
    }

    public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct) => throw new NotSupportedException();
    public int StartDetached(CliInvocation invocation) => throw new NotSupportedException();
}
