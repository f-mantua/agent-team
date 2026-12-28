using System.Diagnostics;
using AgentTeam.Cli;
using AgentTeam.Contracts;
using AgentTeam.Runner;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 006 T020 (quickstart Q1, Q2, Q4): the built `team console` in a tmux pane against a real server. Two projects, each
/// with a live runner waiting on a permission question (the runner files are written and locked by the test, the
/// question is a real message); both show (goal 2 s, test bound 10 s), `y` answers the selected one only. Skipped
/// without tmux.
/// </summary>
public sealed class ConsoleOverviewTests : IAsyncLifetime
{
    private static readonly string TeamExecutable = Path.Combine(AppContext.BaseDirectory, "team");
    private static readonly TimeSpan GenerousBound = TimeSpan.FromSeconds(10);

    private readonly string socket = "at-console-" + Guid.NewGuid().ToString("N")[..8];
    private readonly List<FileLock> locks = [];
    private E2EHarness h = null!;
    private bool tmuxStarted;

    /// <summary>The CLI's data folder (AGENT_TEAM_HOME of <see cref="E2EHarness.Env"/>), not the server's.</summary>
    private string CliData => Path.Combine(h.Home, ".agent-team");

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "tmux: Unix only");
        Assert.SkipWhen(FindOnPath("tmux") is null, "tmux is not installed");
        h = await E2EHarness.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (tmuxStarted)
        {
            await TmuxAsync("kill-server");
        }
        locks.ForEach(l => l.Dispose());
        if (h is not null)
        {
            await h.DisposeAsync();
        }
    }

    [Fact]
    public async Task Two_projects_questions_show_within_2_s_and_y_answers_only_the_selected_one()
    {
        var shop = await ProjectWithQuestionAsync("shop", "dev-1", "Bash: npm test", minutesAgo: 2);
        var api = await ProjectWithQuestionAsync("api", "qa", "Edit: src/app.ts", minutesAgo: 1);
        await h.InitProjectAsync(h.NewProjectDir("web"), "web", ("fe-1", "dev")); // a third project, no runners
        var elsewhere = h.NewProjectDir("elsewhere");

        var clock = Stopwatch.StartNew();
        var exitFile = Path.Combine(h.Home, "console.exit");
        await TmuxAsync("new-session", "-d", "-s", "console", "-x", "100", "-y", "30", "-c", elsewhere,
            "sh", "-c", "\"$@\"; echo $? > \"$0\"", exitFile,
            "env", "-u", "TEAM_AGENT", "-u", "AGENT_TEAM_RUNNER", "-u", "AGENT_TEAM_PROJECT", "-u", "AGENT_TEAM_SERVER",
            $"HOME={h.Home}", $"{CliEnvironment.HomeVariable}={CliData}", TeamExecutable, "console");
        tmuxStarted = true;
        await PaneWhenAsync(s => s.Contains("web  ", StringComparison.Ordinal));
        var firstPaint = clock.Elapsed;
        var screen = await PaneWhenAsync(s => s.Contains("shop · dev-1 · Bash", StringComparison.Ordinal)
            && s.Contains("api · qa · Edit", StringComparison.Ordinal));
        var listed = clock.Elapsed;

        // The product goals (first paint < 1 s, questions < 2 s) are checked by hand in quickstart Q1; under full-suite
        // load the test only bounds them generously (T-20's rule) and reports what it measured.
        TestContext.Current.SendDiagnosticMessage($"first paint (3 projects) {firstPaint}, questions listed {listed}");
        Assert.True(firstPaint < GenerousBound, $"T025: first paint with 3 projects after {firstPaint} (goal 1 s)");
        Assert.True(listed < GenerousBound, $"Q1: both projects' questions listed after {listed} (goal 2 s):\n{screen}");
        // The oldest question (shop) is selected first; yes needs its request on screen.
        await PaneWhenAsync(s => s.Contains("npm test", StringComparison.Ordinal));
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken); // y does nothing for 1 s after the request comes up
        await TmuxAsync("send-keys", "-t", "console", "y");
        await PaneWhenAsync(s => s.Contains("Answered yes to dev-1 (Bash).", StringComparison.Ordinal));

        var answer = Assert.Single(await InboxAsync(shop, "dev-1"), m => m.Type == MessageType.Answer);
        Assert.Equal(("human", "yes", shop.QuestionId), (answer.From, answer.Body, answer.ReplyTo));
        Assert.DoesNotContain(await InboxAsync(api, "qa"), m => m.Type == MessageType.Answer);

        await TmuxAsync("send-keys", "-t", "console", "q");
        // The exit code comes from the wrapper's file: under load tmux sometimes reports a dead pane without a status.
        await EventuallyAsync(() => Task.FromResult(File.Exists(exitFile) && File.ReadAllText(exitFile).Trim().Length > 0), "console quits on q");
        Assert.Equal("0", (await File.ReadAllTextAsync(exitFile)).Trim());
    }

    [Fact]
    public async Task Inside_an_agent_session_team_console_exits_2()
    {
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"));
        var output = new StringWriter();
        var error = new StringWriter();
        var env = h.Env(dir) with
        {
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = CliData, ["TEAM_AGENT"] = "dev-1" },
            Out = output,
            Error = error,
        };

        var exit = await CliApp.RunAsync(["console"], env);

        Assert.Equal(2, exit);
        Assert.Contains("refused inside an agent session (TEAM_AGENT is set)", error.ToString(), StringComparison.Ordinal);
    }

    private sealed record Asked(string Dir, string ProjectId, string QuestionId);

    /// <summary>A project with one agent whose (simulated, locked) runner waits on a real question message.</summary>
    private async Task<Asked> ProjectWithQuestionAsync(string name, string agent, string request, int minutesAgo)
    {
        var dir = h.NewProjectDir(name);
        var projectId = await h.InitProjectAsync(dir, name, (agent, "dev"));
        await File.WriteAllTextAsync(Path.Combine(dir, ".team", "agents.json"),
            $$"""{"version":1,"agents":[{"name":"{{agent}}","role":"dev","cli":"claude"}]}""");
        var sent = await h.TeamAsync(dir, "--as", agent, "send", "human", request, "--type", "question", "--json");
        var question = sent.Json<MessageDto>();
        var files = RunnerFiles.For(CliData, projectId, agent);
        files.EnsureDirectory();
        files.WriteState(new RunnerState
        {
            Agent = agent,
            ProjectId = projectId,
            Cli = "claude",
            Pid = Environment.ProcessId,
            State = RunnerStatus.Running,
            Since = DateTimeOffset.UtcNow,
            SessionId = Guid.NewGuid().ToString(),
            TurnInProgress = true,
        });
        files.WritePermission(new PendingPermission(question.Id, request.Split(':')[0], DateTimeOffset.UtcNow.AddMinutes(-minutesAgo)));
        locks.Add(files.TryLockRunner() ?? throw new InvalidOperationException("runner lock taken"));
        return new Asked(dir, projectId, question.Id);
    }

    private async Task<List<MessageDto>> InboxAsync(Asked project, string agent)
    {
        var res = await h.TeamAsync(project.Dir, "--as", agent, "inbox", "--json");
        return res.Json<List<MessageDto>>();
    }

    private async Task<string> PaneWhenAsync(Func<string, bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        var last = "";
        while (DateTime.UtcNow < deadline)
        {
            last = (await TmuxAsync("capture-pane", "-p", "-t", "console")).Out;
            if (condition(last))
            {
                return last;
            }
            await Task.Delay(50);
        }
        Assert.Fail($"the pane never matched:\n{last}");
        return last;
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition, string what, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(50);
        }
    }

    private async Task<(bool Ok, string Out)> TmuxAsync(params string[] args)
    {
        var info = new ProcessStartInfo("tmux") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        // Own server and config: the pane stays after the console exits, so a crash is visible in the capture.
        var config = Path.Combine(h.Root, "tmux.conf");
        if (!File.Exists(config))
        {
            await File.WriteAllTextAsync(config, "set -g remain-on-exit on\n");
        }
        info.ArgumentList.Add("-f");
        info.ArgumentList.Add(config);
        info.ArgumentList.Add("-L");
        info.ArgumentList.Add(socket);
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        using var process = Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode == 0, output);
    }

    private static string? FindOnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(d => Path.Combine(d, program)).FirstOrDefault(File.Exists);
}
