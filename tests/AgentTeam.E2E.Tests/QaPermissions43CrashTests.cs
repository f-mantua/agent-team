using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;

namespace AgentTeam.E2E.Tests;

/// <summary>QA probe (T-43 round 2): a real `team run-agent` of a lead, killed in the middle of a turn; real time.</summary>
public sealed class QaPermissions43CrashTests : IAsyncLifetime
{
    E2EHarness h = null!;
    FakeCliPath fake = null!;
    string dir = "", projectId = "", dataDir = "";

    static string TeamExecutable => Path.Combine(AppContext.BaseDirectory, "team");
    RunnerFiles Lead => RunnerFiles.For(dataDir, projectId, "tl");

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "process groups and sh shims: Unix only");
        h = await E2EHarness.StartAsync(messagesPerMinute: 2000);
        fake = FakeCliPath.Create();
        dir = h.NewProjectDir("shop");
        projectId = await h.InitProjectAsync(dir, "shop", ("tl", "lead"), ("dev", "dev"));
        dataDir = Path.Combine(h.Home, ".agent-team");
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"), """{"version":1,"agents":[{"name":"tl","role":"lead","cli":"claude"}]}""");
        var recorded = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recorded", "claude-first-turn.jsonl")).Where(l => l.Trim().Length > 0).ToList();
        var sleep = new JsonObject { ["fake"] = "sleep", ["ms"] = 200_000 }.ToJsonString();
        await File.WriteAllLinesAsync(Path.Combine(h.NewProjectDir("scripts"), "tl.jsonl"), [recorded[0], sleep, .. recorded.Skip(1)]);
    }

    public async ValueTask DisposeAsync()
    {
        if (h is null) return;
        await TeamAsync("stop", "--all", "--now");
        if (Lead.IsRunnerLocked() && Lead.ReadState() is { } state) Kill(state.Pid, tree: true);
        foreach (var start in fake.ReadLog().Where(r => r.Event == "start")) Kill(start.Pid, tree: true);
        fake.Dispose();
        await h.DisposeAsync();
    }

    async Task<Run> TeamAsync(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var child = new Dictionary<string, string>(fake.Environment)
        {
            [CliEnvironment.HomeVariable] = dataDir,
            ["HOME"] = h.Home,
            ["FAKE_CLI_SCRIPT"] = Path.Combine(h.Root, "scripts"),
            ["TEAM_EXE"] = TeamExecutable,
            [CliEnvironment.AgentVariable] = "",
            [RunnerEnvironment.Runner] = "",
        };
        var env = h.Env(dir) with
        {
            Out = output,
            Error = error,
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = dataDir, ["PATH"] = fake.PathVariable },
            TeamExecutable = TeamExecutable,
            Processes = new EnvironmentHost(new ProcessHost(), child),
        };
        var exit = await Task.Run(() => CliApp.RunAsync(["--as", "human", .. args], env));
        return new Run(exit, output.ToString(), error.ToString());
    }

    /// <summary>Only what this test started: the runner and the fake CLI.</summary>
    static void Kill(int pid, bool tree)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.ProcessName is "team" || process.ProcessName.StartsWith("AgentTeam.Fake", StringComparison.Ordinal)) process.Kill(tree);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // already gone
        }
    }

    static async Task Eventually(Func<bool> condition, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "timed out: " + what);
            await Task.Delay(50);
        }
    }

    string P(string route, params (string, string)[] more) => Routes.Fill(route, [("projectId", projectId), .. more]);

    [Fact]
    public async Task A_lead_at_work_for_long_keeps_the_request_and_one_killed_mid_turn_hands_it_to_the_human()
    {
        using var dev = h.Http(h.Token(projectId, "dev"));
        async Task<PermissionDto> AskAsync()
        {
            var res = await dev.PostAsJsonAsync(P(Routes.Permissions), new CreatePermissionRequest { Tool = "Bash", Request = "make", Route = PermissionRoute.Lead, Reason = "not in the rules" }, TeamJson.Options);
            Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
            return await E2EHarness.ReadAsync<PermissionDto>(res);
        }
        async Task<PermissionDto> PollAsync(string id) => await E2EHarness.ReadAsync<PermissionDto>(await dev.GetAsync(P(Routes.Permission, ("permissionId", id))));

        var up = await TeamAsync("up", "tl");
        Assert.True(up.ExitCode == 0, up.Error + up.Out);
        await Eventually(() => Lead.ReadState()?.State == RunnerStatus.Waiting, "the lead waits");
        Assert.Equal(0, (await TeamAsync("send", "tl", "a long job")).ExitCode);
        await Eventually(() => Lead.ReadState()?.State == RunnerStatus.Running, "the lead's turn runs");

        // Longer than the 30 s of silence: only the runner's signs of life keep it available.
        var p = await AskAsync();
        var turn = Stopwatch.StartNew();
        while (turn.Elapsed < TimeSpan.FromSeconds(38))
        {
            Assert.Equal(PermissionState.Lead, (await PollAsync(p.Id)).State);
            await Task.Delay(1000);
        }

        Kill(Lead.ReadState()!.Pid, tree: false); // kill -9 of the runner alone: its CLI lives on
        await Eventually(() => !Lead.IsRunnerLocked(), "the runner is gone");
        var dead = Stopwatch.StartNew();
        PermissionDto now;
        do
        {
            await Task.Delay(500);
            now = await PollAsync(p.Id);
        }
        while (now.State == PermissionState.Lead && dead.Elapsed < TimeSpan.FromSeconds(60));

        Assert.Equal((PermissionState.Human, "no lead is available"), (now.State, now.RouteReason));
        Assert.True(dead.Elapsed < TimeSpan.FromSeconds(33.5), $"handed over after {dead.Elapsed}");
        Assert.True(dead.Elapsed > TimeSpan.FromSeconds(15), $"too early: {dead.Elapsed}");
        TestContext.Current.SendDiagnosticMessage($"handed over after {dead.Elapsed}");
        Assert.Equal(PermissionState.Human, (await AskAsync()).State); // the next one does not wait at all

        using var tl = h.Http(h.Token(projectId, "tl"));
        var inbox = (await tl.GetFromJsonAsync<List<MessageDto>>(P(Routes.Inbox), TeamJson.Options))!;
        Assert.DoesNotContain(inbox, m => m.Thread == "perm-dev"); // no turn about it when the lead comes back
    }
}
