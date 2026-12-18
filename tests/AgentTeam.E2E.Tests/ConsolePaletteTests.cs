using System.Text.Json.Nodes;
using AgentTeam.Cli;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Runner;
using AgentTeam.FakeCli;
using AgentTeam.Runner;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 006 T040 (quickstart Q7): the console's palette driven through its model, no terminal needed. A real runner (FakeCli
/// as claude) for dev-1; `task add "Login form" --assign dev-1` typed in the palette creates the task and starts dev-1's
/// turn; `up --as dev-1` and `serve` are refused before anything runs.
/// </summary>
public sealed class ConsolePaletteTests : IAsyncLifetime
{
    private static readonly string TeamExecutable = Path.Combine(AppContext.BaseDirectory, "team");

    private E2EHarness h = null!;
    private FakeCliPath fake = null!;
    private string dir = "";
    private string projectId = "";
    private string scripts = "";

    private string CliData => Path.Combine(h.Home, ".agent-team");

    public async ValueTask InitializeAsync()
    {
        h = await E2EHarness.StartAsync();
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"));
        scripts = h.NewProjectDir("scripts");
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"),
            """{"version":1,"agents":[{"name":"dev-1","role":"dev","cli":"claude"}]}""");
        var recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", "claude-first-turn.jsonl"))
            .Where(l => l.Trim().Length > 0).ToList();
        var ack = new JsonObject
        {
            ["fake"] = "exec",
            ["argv"] = new JsonArray("${TEAM_EXE}", "--as", "${TEAM_AGENT}", "ack", "--all"),
        }.ToJsonString();
        await File.WriteAllLinesAsync(Path.Combine(scripts, "dev-1.jsonl"), [recorded[0], ack, .. recorded.Skip(1)]);
    }

    public async ValueTask DisposeAsync()
    {
        if (h is null)
        {
            return;
        }
        var env = Environment(new StringWriter());
        await CliApp.RunAsync(["--as", "human", "stop", "--all", "--now"], env);
        var files = Files();
        if (files.IsRunnerLocked() && files.ReadState() is { } state)
        {
            Kill(state.Pid);
        }
        foreach (var start in fake.ReadLog().Where(r => r.Event == "start"))
        {
            Kill(start.Pid);
        }
        fake.Dispose();
        await h.DisposeAsync();
    }

    [Fact]
    public async Task A_task_added_in_the_palette_starts_the_assignees_turn_and_wrong_lines_are_refused()
    {
        var palette = new Palette(Environment(new StringWriter()));
        var project = new KnownProject(projectId, "shop", dir, h.ServerUrl, DateTimeOffset.UtcNow);
        var up = await palette.RunAsync(project, ["up", "dev-1"], _ => Task.FromResult(true), TestContext.Current.CancellationToken);
        Assert.True(up.Ok, up.Output);
        await EventuallyAsync(() => Files().ReadState()?.State == RunnerStatus.Waiting, "runner waiting");

        var added = await palette.RunAsync(project, Palette.SplitCommandLine("task add \"Login form\" --assign dev-1"),
            _ => Task.FromResult(false), TestContext.Current.CancellationToken);

        Assert.True(added.Ok, added.Output);
        var board = await TeamAsync("board");
        Assert.Contains("Login form", board.Out, StringComparison.Ordinal);
        await EventuallyAsync(() => Files().ReadState() is { LastTurn: not null }, "dev-1's turn started");

        var asOther = await palette.RunAsync(project, Palette.SplitCommandLine("up --as dev-1"), _ => Task.FromResult(true),
            TestContext.Current.CancellationToken);
        var serve = await palette.RunAsync(project, Palette.SplitCommandLine("serve"), _ => Task.FromResult(true),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, asOther.ExitCode);
        Assert.Contains("--as is not available in the console", asOther.Output, StringComparison.Ordinal);
        Assert.Equal(2, serve.ExitCode);
        Assert.Contains("run it in a terminal of its own", serve.Output, StringComparison.Ordinal);
    }

    private RunnerFiles Files() => RunnerFiles.For(CliData, projectId, "dev-1");

    /// <summary>The console's environment: the test's data folder, the FakeCli on PATH for the runners `up` starts.</summary>
    private CliEnvironment Environment(StringWriter output)
    {
        var children = new Dictionary<string, string>(fake.Environment)
        {
            [CliEnvironment.HomeVariable] = CliData,
            ["HOME"] = h.Home,
            ["FAKE_CLI_SCRIPT"] = scripts,
            ["TEAM_EXE"] = TeamExecutable,
            [CliEnvironment.AgentVariable] = "",
            [RunnerEnvironment.Runner] = "",
        };
        return h.Env(dir) with
        {
            Out = output,
            Error = output,
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = CliData, ["PATH"] = fake.PathVariable },
            TeamExecutable = TeamExecutable,
            Processes = new EnvironmentHost(new ProcessHost(), children),
        };
    }

    private async Task<(int Exit, string Out)> TeamAsync(params string[] args)
    {
        var output = new StringWriter();
        var exit = await Task.Run(() => CliApp.RunAsync(["--as", "human", .. args], Environment(output)));
        return (exit, output.ToString());
    }

    private static async Task EventuallyAsync(Func<bool> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(50);
        }
    }

    private static void Kill(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            if (process.ProcessName is "team" || process.ProcessName.StartsWith("AgentTeam.Fake", StringComparison.Ordinal))
            {
                process.Kill();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
        }
    }
}
