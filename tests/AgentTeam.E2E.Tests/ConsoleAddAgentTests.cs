using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentTeam.Cli;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Profiles;
using AgentTeam.Cli.Runner;
using AgentTeam.FakeCli;
using AgentTeam.Runner;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 006 T048 (quickstart Q8): add `tester-2` from the built-in `tester` profile in a real git repository with the FakeCli
/// as claude: worktree on agent/tester-2, TEAM.md copied, agents.json entry, runner waiting, starting prompt delivered;
/// adding it again is refused before anything changes.
/// </summary>
public sealed class ConsoleAddAgentTests : IAsyncLifetime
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
        Assert.SkipWhen(FindOnPath("git") is null, "git is not installed");
        h = await E2EHarness.StartAsync();
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester-2", "tester"));
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"),
            """{"version":1,"agents":[{"name":"dev-1","role":"dev","cli":"claude"}]}""");
        await File.WriteAllTextAsync(Path.Combine(dir, "README.md"), "shop\n");
        await GitAsync(dir, "init", "-q", "-b", "main");
        await GitAsync(dir, "add", "README.md");
        await GitAsync(dir, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "first");
        scripts = h.NewProjectDir("scripts");
        var recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", "claude-first-turn.jsonl"))
            .Where(l => l.Trim().Length > 0).ToList();
        var ack = new JsonObject
        {
            ["fake"] = "exec",
            ["argv"] = new JsonArray("${TEAM_EXE}", "--as", "${TEAM_AGENT}", "ack", "--all"),
        }.ToJsonString();
        await File.WriteAllLinesAsync(Path.Combine(scripts, "tester-2.jsonl"), [recorded[0], ack, .. recorded.Skip(1)]);
    }

    public async ValueTask DisposeAsync()
    {
        if (h is null)
        {
            return;
        }
        await CliApp.RunAsync(["--as", "human", "stop", "--all", "--now"], Environment());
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
    public async Task A_tester_from_the_built_in_profile_gets_a_worktree_an_entry_a_runner_and_its_prompt_and_a_repeat_is_refused()
    {
        var env = Environment();
        var project = new KnownProject(projectId, "shop", dir, h.ServerUrl, DateTimeOffset.UtcNow);
        var profile = ProfileStore.BuiltIn().Single(p => p.Name == "tester");
        var folder = ProfileForms.DefaultFolder(dir, "tester-2");
        var run = new AddAgentRun(new AddAgentHost(env, new ConsoleActions(env)));
        var ct = TestContext.Current.CancellationToken;

        var report = await run.RunAsync(new AddAgentRequest(project, profile, "tester-2", folder), _ => { }, ct);

        Assert.True(report.Ok, report.Text("tester-2"));
        Assert.True(File.Exists(Path.Combine(folder, "README.md")));
        Assert.True(File.Exists(Path.Combine(folder, "TEAM.md")));
        Assert.Equal("agent/tester-2", (await GitAsync(folder, "rev-parse", "--abbrev-ref", "HEAD")).Trim());
        var entry = JsonNode.Parse(File.ReadAllText(AgentsFile.PathIn(dir)))!["agents"]!.AsArray().Single(a => (string)a!["name"]! == "tester-2")!;
        Assert.Equal(("tester", "edits", "../shop-tester-2"), ((string)entry["role"]!, (string)entry["permissions"]!, (string)entry["workdir"]!));
        // The starting prompt is already sent: the runner may be waiting or, under load, already in the turn it started.
        Assert.Contains(RunnerStatusReader.Read(Files()).Display, new[] { DisplayState.Waiting, DisplayState.Attached });
        await EventuallyAsync(() => Files().ReadState() is { LastTurn: not null }, "the starting prompt started a turn");

        var before = File.ReadAllText(AgentsFile.PathIn(dir));
        var again = await run.RunAsync(new AddAgentRequest(project, profile, "tester-2", ProfileForms.DefaultFolder(dir, "tester-3")), _ => { }, ct);

        Assert.False(again.Ok);
        Assert.Empty(again.Done);
        Assert.Contains("already in .team/agents.json", again.Failure, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(AgentsFile.PathIn(dir)));
        Assert.False(Directory.Exists(ProfileForms.DefaultFolder(dir, "tester-3")));
    }

    private RunnerFiles Files() => RunnerFiles.For(CliData, projectId, "tester-2");

    private CliEnvironment Environment()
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
            Out = new StringWriter(),
            Error = new StringWriter(),
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = CliData, ["PATH"] = fake.PathVariable },
            TeamExecutable = TeamExecutable,
            Processes = new EnvironmentHost(new ProcessHost(), children),
        };
    }

    private static async Task<string> GitAsync(string cwd, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)}: {error}");
        return output;
    }

    private static async Task EventuallyAsync(Func<bool> condition, string what, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(50);
        }
    }

    private static string? FindOnPath(string program) =>
        (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists);

    private static void Kill(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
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
