using System.Collections.Concurrent;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// T-21 (R-03): a first turn interrupted after the CLI created the session must not leave sessionCreated=false, or every
/// next turn runs `--session-id` again and fails "Session ID … is already in use". Real <see cref="ClaudeAdapter"/>, fake process.
/// </summary>
public sealed class RunnerSessionCreatedTests : IAsyncLifetime
{
    private const string Server = "http://127.0.0.1:5199";
    private static readonly AgentSpec Spec = new() { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/work/shop" };

    private CliHarness h = null!;
    private string projectId = "";
    private RunnerFiles files = null!;
    private readonly Host host = new();
    private readonly CancellationTokenSource cts = new();
    private Task<RunnerExit>? run;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        projectId = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        files = RunnerFiles.For(h.Dirs.DataDir, projectId, "be-dev");
    }

    public async ValueTask DisposeAsync()
    {
        if (run is { IsCompleted: false })
        {
            files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (TimeoutException)
            {
                await cts.CancelAsync();
            }
        }

        cts.Dispose();
        await h.DisposeAsync();
    }

    [Fact]
    public async Task A_first_turn_stopped_after_the_cli_reported_our_session_marks_it_created()
    {
        host.Turn = async (invocation, stdout, _, ct) =>
        {
            stdout(Init(SessionOf(invocation)));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => host.Turns.Count == 1, "turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));

        var state = files.ReadState()!;
        Assert.Equal(TurnOutcome.Interrupted, state.LastTurn!.Outcome);
        Assert.True(state.SessionCreated, "the CLI reported our session: it exists");
    }

    /// <summary>Whatever the outcome: a turn that fails on its own after the CLI reported our session still created it.</summary>
    [Fact]
    public async Task A_first_turn_that_fails_after_the_cli_reported_our_session_marks_it_created()
    {
        host.Turn = (invocation, stdout, stderr, _) =>
        {
            stdout(Init(SessionOf(invocation)));
            stderr("Error: something broke");
            return Task.FromResult(1);
        };
        Start(new RunnerTimings
        {
            TurnBackoff = [TimeSpan.FromSeconds(30)],
            Poll = TimeSpan.FromMilliseconds(10),
            WaitPerCall = TimeSpan.FromSeconds(1),
        });
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: 1, LastTurn.EndedAt: not null }, "failure counted");

        var state = files.ReadState()!;
        Assert.Equal(TurnOutcome.Failed, state.LastTurn!.Outcome);
        Assert.True(state.SessionCreated, "the CLI reported our session: it exists");
    }

    [Fact]
    public async Task A_first_turn_stopped_before_the_cli_reported_a_session_leaves_it_not_created()
    {
        host.Turn = async (_, _, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => host.Turns.Count == 1, "turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(files.ReadState()!.SessionCreated);
    }

    [Fact]
    public async Task A_first_turn_stopped_after_the_cli_reported_another_session_leaves_it_not_created()
    {
        host.Turn = async (_, stdout, _, ct) =>
        {
            stdout(Init(Guid.NewGuid().ToString()));
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => host.Turns.Count == 1, "turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(files.ReadState()!.SessionCreated);
    }

    [Fact]
    public async Task Session_already_in_use_on_create_retries_once_with_resume()
    {
        host.Turn = (invocation, stdout, stderr, _) =>
        {
            var id = SessionOf(invocation);
            if (invocation.Arguments.Contains("--session-id"))
            {
                stderr($"Error: Session ID {id} is already in use.");
                return Task.FromResult(1);
            }
            stdout(Init(id));
            stdout(Result(id));
            return Task.FromResult(0);
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => host.Turns.Count >= 2 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "retry done");

        var turns = host.Turns.ToList();
        Assert.Equal(2, turns.Count);
        Assert.Contains("--session-id", turns[0].Arguments);
        Assert.Contains("--resume", turns[1].Arguments);
        var state = files.ReadState()!;
        Assert.True(state.SessionCreated);
        Assert.Equal(TurnOutcome.Ok, state.LastTurn!.Outcome);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.Contains("session_in_use", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    /// <summary>The reverse: marked created by a canceled turn, but the CLI had not saved it yet: create it again, once.</summary>
    [Fact]
    public async Task Session_not_found_on_resume_retries_once_creating_it_with_the_introduction()
    {
        var first = true;
        host.Turn = async (invocation, stdout, stderr, ct) =>
        {
            var id = SessionOf(invocation);
            if (first)
            {
                first = false;
                stdout(Init(id));
                await Task.Delay(Timeout.Infinite, ct);
            }
            if (invocation.Arguments.Contains("--resume"))
            {
                stderr($"No conversation found with session ID: {id}");
                return 1;
            }
            stdout(Init(id));
            stdout(Result(id));
            return 0;
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");
        await SendAsync("please build");
        await Eventually(() => host.Turns.Count == 1, "first turn running");
        await Task.Delay(100);
        files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(files.ReadState()!.SessionCreated);

        Start();
        await SendAsync("and test");
        await Eventually(() => host.Turns.Count >= 3 && files.ReadState() is { TurnInProgress: false, State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "retry done");

        var turns = host.Turns.ToList();
        Assert.Equal(3, turns.Count);
        Assert.Contains("--resume", turns[1].Arguments);
        Assert.Contains("--session-id", turns[2].Arguments);
        Assert.Equal(Prompts.First(Spec, []).Split('\n')[0], turns[2].Arguments[1].Split('\n')[0]);
        var state = files.ReadState()!;
        Assert.True(state.SessionCreated);
        Assert.Equal(TurnOutcome.Ok, state.LastTurn!.Outcome);
        Assert.Equal(0, state.ConsecutiveFailures);
        Assert.Contains("session_missing", File.ReadAllText(files.LogPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Another_session_already_in_use_is_a_normal_failure()
    {
        host.Turn = (invocation, _, stderr, _) =>
        {
            stderr($"Error: Session ID {Guid.NewGuid()} is already in use.");
            return Task.FromResult(1);
        };
        Start();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting");

        await SendAsync("please build");
        await Eventually(() => files.ReadState() is { ConsecutiveFailures: >= 1 }, "failure counted");

        Assert.All(host.Turns, t => Assert.Contains("--session-id", t.Arguments));
        Assert.False(files.ReadState()!.SessionCreated);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------

    private static string Init(string session) =>
        $$"""{"type":"system","subtype":"init","session_id":"{{session}}"}""";

    private static string Result(string session) =>
        $$"""{"type":"result","subtype":"success","is_error":false,"result":"done","session_id":"{{session}}","total_cost_usd":0.01}""";

    private static string SessionOf(CliInvocation invocation)
    {
        var args = invocation.Arguments.ToList();
        var i = args.IndexOf("--session-id");
        return args[(i >= 0 ? i : args.IndexOf("--resume")) + 1];
    }

    private void Start(RunnerTimings? timings = null)
    {
        var loop = new RunnerLoop(new RunnerLoopOptions
        {
            Files = files,
            Agent = new RunnerAgent(projectId, Server, Spec),
            Adapter = new ClaudeAdapter(),
            Host = host,
            Connect = _ => Task.FromResult(TeamApiClient.Create(h.Environment(), Server, new CredentialStore(h.Dirs.DataDir).Get(projectId, "be-dev"))),
            TeamExecutable = "/opt/team/team",
            CliExecutable = "/usr/bin/claude",
            Timings = timings ?? new RunnerTimings
            {
                TurnBackoff = [TimeSpan.FromMilliseconds(50)],
                ServerBackoff = [TimeSpan.FromMilliseconds(50)],
                Poll = TimeSpan.FromMilliseconds(10),
                WaitPerCall = TimeSpan.FromSeconds(1),
            },
        });
        run = Task.Run(() => loop.RunAsync(cts.Token));
    }

    private async Task SendAsync(string body)
    {
        var res = await h.RunAsync("send", "be-dev", body);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(10);
        }
    }

    private sealed class Host : IProcessHost
    {
        public ConcurrentQueue<CliInvocation> Turns { get; } = new();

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
}
