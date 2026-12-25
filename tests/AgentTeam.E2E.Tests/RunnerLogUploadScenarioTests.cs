using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 007 T024: the runner uploads its log while it works. Real server + SQLite, the real <see cref="RunnerLoop"/> with the
/// FakeCli as the agent's CLI. What the board reads (GET runner-log / runner-turns) is what `team logs` shows, and a
/// server that goes away mid-turn changes nothing for the turn: the lines arrive when it is back.
/// </summary>
public sealed class RunnerLogUploadScenarioTests : IAsyncLifetime
{
    private static readonly RunnerTimings Timings = new()
    {
        TurnBackoff = [TimeSpan.FromMilliseconds(200)],
        ServerBackoff = [TimeSpan.FromMilliseconds(200)],
        Poll = TimeSpan.FromMilliseconds(50),
        WaitPerCall = TimeSpan.FromSeconds(5),
    };

    private E2EHarness h = null!;
    private FakeCliPath fake = null!;
    private string dir = "";
    private string projectId = "";
    private string scripts = "";
    private RunnerFiles? files;
    private Task<RunnerExit>? run;

    public async ValueTask InitializeAsync()
    {
        h = await E2EHarness.StartAsync();
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"));
        scripts = h.NewProjectDir("scripts");
    }

    public async ValueTask DisposeAsync()
    {
        if (files is not null && run is { IsCompleted: false })
        {
            files.RequestStop(new StopRequest(true, DateTimeOffset.UtcNow));
            try
            {
                await run.WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (Exception)
            {
                // reported by the test itself
            }
        }

        fake.Dispose();
        await h.DisposeAsync();
    }

    [Fact]
    public async Task The_lines_the_board_reads_are_the_lines_team_logs_shows()
    {
        Script(Sleep(300));
        StartRunner();
        await Eventually(() => files!.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");

        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "human", "send", "dev-1", "please build the login page")).ExitCode);
        await Eventually(() => files!.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done");

        using var board = await BoardAsync();
        var usage = await board.GetFromJsonAsync<UsageSnapshot>(Routes.Fill(Routes.Usage, ("projectId", projectId)), TeamJson.Options);
        Assert.Equal(1, usage!.Agents["dev-1"].TurnsLastHour);
        var uploaded = await Eventually(async () =>
        {
            var log = await ReadLogAsync(board);
            return log.Lines.Any(l => l.Text.Contains("turn 1", StringComparison.OrdinalIgnoreCase)
                && l.Text.Contains("ok", StringComparison.OrdinalIgnoreCase)) ? log : null;
        }, "the turn's lines uploaded");
        Assert.True(uploaded.HasRunner);

        var turns = (await board.GetFromJsonAsync<RunnerTurnsDto>(Path("runner-turns"), TeamJson.Options))!.Turns;
        var turn = Assert.Single(turns);
        Assert.Equal(1, turn.Turn);
        Assert.Equal("ok", turn.Outcome);
        Assert.NotNull(turn.EndedAt);

        // The same text as the local view: every uploaded line of the turn is a line `team logs` printed (it shows turns only).
        var logs = await h.TeamAsync(dir, "logs", "dev-1");
        Assert.Equal(0, logs.ExitCode);
        Assert.All(uploaded.Lines.Where(l => l.Turn == 1 && l.Kind != RunnerLogKind.Gap), l =>
            Assert.Contains(l.Text, logs.Out, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_server_restart_in_the_middle_of_a_turn_does_not_touch_the_turn_and_the_lines_arrive_later()
    {
        Script(Sleep(3000));
        StartRunner();
        await Eventually(() => files!.ReadState()?.State == RunnerStatus.Waiting, "runner waiting");

        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "human", "send", "dev-1", "please build")).ExitCode);
        await Eventually(() => fake.ReadLog().Any(r => r.Event == "start"), "turn started");

        await h.StopServerAsync();
        await Task.Delay(1000);
        await h.StartServerAsync();

        await Eventually(() => files!.ReadState() is { State: RunnerStatus.Waiting, LastTurn.EndedAt: not null }, "turn done", 30);
        var state = files!.ReadState()!;
        Assert.Equal(TurnOutcome.Ok, state.LastTurn!.Outcome);
        Assert.Equal(0, state.ConsecutiveFailures);

        using var board = await BoardAsync();
        var log = await Eventually(async () =>
        {
            var current = await ReadLogAsync(board);
            return current.Lines.Count > 0 ? current : null;
        }, "lines uploaded after the restart", 30);
        Assert.True(log.HasRunner);
        Assert.Equal(log.Lines.Select(l => l.Seq).OrderBy(s => s), log.Lines.Select(l => l.Seq));
    }

    // ---- helpers -----------------------------------------------------------------------------------------------
    [Fact]
    public async Task Held_messages_survive_stop_and_ack_before_clear()
    {
        var ct = TestContext.Current.CancellationToken;
        using var api = TeamApiClient.Create(h.Env(dir), h.ServerUrl, h.Token(projectId, "dev-1"));
        var id = Ulid.NewUlid().ToString();
        await api.StartAttemptAsync(projectId, "dev-1", id, new("claude", "s", true), ct);
        await api.FinishAttemptAsync(projectId, "dev-1", id, new(DateTimeOffset.UtcNow, "failed", ClaudeLimit:true), ct);
        Script(Sleep(100));
        StartRunner();
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "human", "send", "dev-1", "deferred")).ExitCode);
        await Eventually(() => files!.ReadState()?.State == RunnerStatus.Paused, "paused for shared limit");
        files!.RequestStop(new StopRequest(false, DateTimeOffset.UtcNow));
        await run!.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Empty(fake.ReadLog());
        var message = Assert.Single(await api.InboxAsync(projectId, true, 100, ct));
        await api.AckAsync(projectId, [message.Id], ct);
        using var human = h.Http(h.Token(projectId, "human"));
        (await human.DeleteAsync(Routes.Fill(Routes.Usage, ("projectId", projectId)) + "/claude-limit", ct)).EnsureSuccessStatusCode();
        files.ClearStop();
        StartRunner();
        await Eventually(() => files.ReadState()?.State == RunnerStatus.Waiting, "waiting after clearance");
        Assert.Empty(fake.ReadLog());
    }


    private string Path(string leaf) => $"/api/v2/projects/{projectId}/agents/dev-1/{leaf}";

    private async Task<HttpClient> BoardAsync()
    {
        var access = (await h.TeamAsync(dir, "--as", "human", "--json", "board", "--web", "--no-open")).Json<BoardAccessDto>();
        return h.Http(access.Token);
    }

    private async Task<RunnerLogDto> ReadLogAsync(HttpClient board) =>
        (await board.GetFromJsonAsync<RunnerLogDto>(Path("runner-log"), TeamJson.Options))!;

    private void StartRunner()
    {
        var agent = new AgentSpec { Name = "dev-1", Role = "dev", Cli = "claude", Workdir = dir, Permissions = PermissionProfile.Edits };
        files = RunnerFiles.For(System.IO.Path.Combine(h.Home, ".agent-team"), projectId, "dev-1");
        var env = new Dictionary<string, string>(fake.Environment)
        {
            ["AGENT_TEAM_HOME"] = System.IO.Path.Combine(h.Home, ".agent-team"),
            ["FAKE_CLI_SCRIPT"] = scripts,
            ["TEAM_EXE"] = System.IO.Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "team.exe" : "team"),
        };
        var loop = new RunnerLoop(new RunnerLoopOptions
        {
            Files = files,
            Agent = new RunnerAgent(projectId, h.ServerUrl, agent),
            Adapter = new WithEnvironment(Adapters.Find("claude")!, env),
            Host = new ProcessHost(),
            Connect = _ => Task.FromResult(TeamApiClient.Create(h.Env(dir), h.ServerUrl, h.Token(projectId, "dev-1"))),
            TeamExecutable = System.IO.Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "team.exe" : "team"),
            CliExecutable = fake.ExecutablePath("claude"),
            CliVersion = "2.1.341",
            Timings = Timings,
        });
        run = Task.Run(() => loop.RunAsync(CancellationToken.None));
    }

    private void Script(params string[] directives)
    {
        var recorded = File.ReadAllLines(System.IO.Path.Combine(AppContext.BaseDirectory, "Recorded", "claude-first-turn.jsonl"))
            .Where(l => l.Trim().Length > 0).ToList();
        File.WriteAllLines(System.IO.Path.Combine(scripts, "dev-1.jsonl"), [recorded[0], .. directives, .. recorded.Skip(1)]);
    }

    private static string Sleep(int ms) => new JsonObject { ["fake"] = "sleep", ["ms"] = ms }.ToJsonString();

    private static async Task Eventually(Func<bool> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(25);
        }
    }

    private static async Task<T> Eventually<T>(Func<Task<T?>> read, string what, int seconds = 15) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (true)
        {
            if (await read() is { } value)
            {
                return value;
            }
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(50);
        }
    }

    /// <summary>Adds the test's variables (FakeCli log/script, AGENT_TEAM_HOME) to every invocation of the real adapter.</summary>
    private sealed class WithEnvironment(ICliAdapter inner, IReadOnlyDictionary<string, string> extra) : ICliAdapter
    {
        public string Cli => inner.Cli;
        public string ExecutableName => inner.ExecutableName;
        public Version MinimumVersion => inner.MinimumVersion;
        public IReadOnlyList<(string Field, string Message)> Validate(AgentSpec agent) => inner.Validate(agent);
        public Version? ParseVersion(string versionOutput) => inner.ParseVersion(versionOutput);
        public CliInvocation BuildTurn(TurnRequest request) => Add(inner.BuildTurn(request));
        public CliInvocation BuildAttach(TurnRequest request) => Add(inner.BuildAttach(request));
        public TurnReport Summarize(IReadOnlyList<string> stdout, IReadOnlyList<string> stderr, int exitCode) => inner.Summarize(stdout, stderr, exitCode);
        public string? Describe(string stdoutLine) => inner.Describe(stdoutLine);

        private CliInvocation Add(CliInvocation invocation)
        {
            var env = new Dictionary<string, string>(invocation.Environment);
            foreach (var (key, value) in extra)
            {
                env[key] = value;
            }

            return invocation with { Environment = env };
        }
    }
}
