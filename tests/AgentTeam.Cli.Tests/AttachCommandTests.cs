using System.Text.Json.Nodes;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests;

/// <summary>`team attach &lt;name&gt; [--now]` (specs/005 FR-017): the session lock around an interactive CLI, with a fake process host.</summary>
public sealed class AttachCommandTests : IDisposable
{
    readonly TempDirs dirs = new();
    readonly RunnerFiles files;
    static readonly CliInvocation Invocation = new("/usr/bin/claude", ["--resume", "s1"], "/work/shop", new Dictionary<string, string> { ["TEAM_AGENT"] = "be-dev" });

    public AttachCommandTests()
    {
        files = RunnerFiles.For(dirs.DataDir, "01PROJECT", "be-dev");
        files.EnsureDirectory();
    }

    public void Dispose() => dirs.Dispose();

    /// <summary>Records the interactive run; can block until released, return an exit code or throw.</summary>
    sealed class FakeHost : IProcessHost
    {
        public List<CliInvocation> Interactive { get; } = [];
        public Func<RunnerFiles, int> OnRun { get; init; } = _ => 0;
        public required RunnerFiles Files { get; init; }
        public bool SessionLockedDuringRun { get; private set; }

        public Task<ProcessResult> RunAsync(CliInvocation invocation, Action<string> onStdout, Action<string> onStderr, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<int> RunInteractiveAsync(CliInvocation invocation, CancellationToken ct)
        {
            Interactive.Add(invocation);
            SessionLockedDuringRun = Files.IsSessionLocked();
            return Task.FromResult(OnRun(Files));
        }

        public int StartDetached(CliInvocation invocation) => throw new NotSupportedException();
    }

    AttachSession Session(FakeHost host, List<string> said, List<string>? interrupts = null) => new(
        files, host, () => Invocation, () => interrupts?.Add("interrupt"), said.Add, TimeProvider.System, TimeSpan.FromMilliseconds(10));

    List<string> Events() => File.Exists(files.LogPath)
        ? File.ReadAllLines(files.LogPath).Select(l => (string)JsonNode.Parse(l)!["event"]!).ToList()
        : [];

    [Fact]
    public async Task Free_session_runs_the_cli_interactively_holding_the_lock_and_returns_its_exit_code()
    {
        var host = new FakeHost { Files = files, OnRun = _ => 7 };
        var said = new List<string>();

        var exit = await Session(host, said).RunAsync(now: false, CancellationToken.None);

        Assert.Equal(7, exit);
        Assert.Same(Invocation, Assert.Single(host.Interactive));
        Assert.True(host.SessionLockedDuringRun);
        Assert.False(files.IsSessionLocked());
        Assert.Empty(said);
        Assert.Equal(["attached", "detached"], Events());
    }

    [Fact]
    public async Task A_turn_in_progress_is_waited_for_and_said()
    {
        var host = new FakeHost { Files = files };
        var said = new List<string>();
        var turn = files.TryLockSession()!;

        var attach = Session(host, said).RunAsync(now: false, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(attach.IsCompleted);
        Assert.Equal(["waiting for the current turn…"], said);
        Assert.Empty(host.Interactive);

        turn.Dispose();
        Assert.Equal(0, await attach.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Single(host.Interactive);
        Assert.Equal(["attach_wait", "attached", "detached"], Events());
    }

    [Fact]
    public async Task Now_requests_an_interrupt_of_the_current_turn()
    {
        var host = new FakeHost { Files = files };
        var said = new List<string>();
        var interrupts = new List<string>();
        var turn = files.TryLockSession()!;

        var attach = Session(host, said, interrupts).RunAsync(now: true, CancellationToken.None);
        await Task.Delay(100);
        Assert.Equal(["interrupt"], interrupts);
        Assert.Equal(["interrupting the current turn…"], said);

        turn.Dispose();
        Assert.Equal(0, await attach.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Now_with_a_free_session_interrupts_nothing()
    {
        var interrupts = new List<string>();

        await Session(new FakeHost { Files = files }, [], interrupts).RunAsync(now: true, CancellationToken.None);

        Assert.Empty(interrupts);
    }

    [Fact]
    public async Task The_lock_is_released_when_the_cli_fails_to_start()
    {
        var host = new FakeHost { Files = files, OnRun = _ => throw new InvalidOperationException("cannot start claude") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => Session(host, []).RunAsync(now: false, CancellationToken.None));

        Assert.False(files.IsSessionLocked());
        Assert.Equal(["attached", "detached"], Events());
    }

    [Fact]
    public async Task Canceling_while_waiting_never_runs_the_cli()
    {
        var host = new FakeHost { Files = files };
        using var turn = files.TryLockSession()!;
        using var cts = new CancellationTokenSource();

        var attach = Session(host, []).RunAsync(now: false, cts.Token);
        await Task.Delay(50);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attach);
        Assert.Empty(host.Interactive);
    }
}
