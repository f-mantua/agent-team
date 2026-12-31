using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Runner;
using AgentTeam.FakeCli;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// Shared setup: real server + SQLite, and the real <see cref="RunnerLoop"/> of dev-1 with the FakeCli as its CLI. The project
/// also has a tester, without a runner.
/// </summary>
public abstract class FakeCliRunnerScenario : IAsyncLifetime
{
    private static readonly RunnerTimings Timings = new()
    {
        TurnBackoff = [TimeSpan.FromMilliseconds(200)],
        ServerBackoff = [TimeSpan.FromMilliseconds(200)],
        Poll = TimeSpan.FromMilliseconds(50),
        WaitPerCall = TimeSpan.FromSeconds(5),
    };

    internal E2EHarness h = null!;
    private protected FakeCliPath fake = null!;
    protected string dir = "";
    protected string projectId = "";
    private string scripts = "";
    protected RunnerFiles? files;
    protected Task<RunnerExit>? run;

    public async ValueTask InitializeAsync()
    {
        h = await E2EHarness.StartAsync();
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));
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
        GC.SuppressFinalize(this);
    }

    protected void StartRunner()
    {
        var agent = new AgentSpec { Name = "dev-1", Role = "dev", Cli = "claude", Workdir = dir, Permissions = PermissionProfile.Edits };
        files = RunnerFiles.For(Path.Combine(h.Home, ".agent-team"), projectId, "dev-1");
        var env = new Dictionary<string, string>(fake.Environment)
        {
            ["AGENT_TEAM_HOME"] = Path.Combine(h.Home, ".agent-team"),
            ["FAKE_CLI_SCRIPT"] = scripts,
            ["TEAM_EXE"] = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "team.exe" : "team"),
        };
        var loop = new RunnerLoop(new RunnerLoopOptions
        {
            Files = files,
            Agent = new RunnerAgent(projectId, h.ServerUrl, agent),
            Adapter = new WithEnvironment(Adapters.Find("claude")!, env),
            Host = new ProcessHost(),
            Connect = _ => Task.FromResult(TeamApiClient.Create(h.Env(dir), h.ServerUrl, h.Token(projectId, "dev-1"))),
            TeamExecutable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "team.exe" : "team"),
            CliExecutable = fake.ExecutablePath("claude"),
            CliVersion = "2.1.341",
            Timings = Timings,
        });
        run = Task.Run(() => loop.RunAsync(CancellationToken.None));
    }

    /// <summary>What dev-1's CLI does in every turn, after the recorded start of a session.</summary>
    protected void Script(params string[] directives)
    {
        var recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", "claude-first-turn.jsonl"))
            .Where(l => l.Trim().Length > 0).ToList();
        File.WriteAllLines(Path.Combine(scripts, "dev-1.jsonl"), [recorded[0], .. directives, .. recorded.Skip(1)]);
    }

    protected static string Sleep(int ms) => new JsonObject { ["fake"] = "sleep", ["ms"] = ms }.ToJsonString();

    protected static async Task Eventually(Func<bool> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(25);
        }
    }

    protected static async Task<T> Eventually<T>(Func<Task<T?>> read, string what, int seconds = 15) where T : class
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
        public ProviderDescriptor Descriptor => inner.Descriptor;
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
