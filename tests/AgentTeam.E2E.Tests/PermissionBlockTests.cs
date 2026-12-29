using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Cli;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// 010 T027 (US3): the human blocks a lead's approval within its undo window, from the built `team console` in a tmux pane
/// against a real server. The agent polls all the time, as `team permit` does. Skipped without tmux.
/// </summary>
public sealed class PermissionBlockTests : IAsyncLifetime
{
    private static readonly string TeamExecutable = Path.Combine(AppContext.BaseDirectory, "team");

    private readonly string socket = "at-block-" + Guid.NewGuid().ToString("N")[..8];
    private E2EHarness h = null!;
    private string dir = "";
    private string pid = "";
    private bool tmuxStarted;

    public async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(), "tmux: Unix only");
        Assert.SkipWhen(!(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => File.Exists(Path.Combine(d, "tmux"))),
            "tmux is not installed");
        h = await E2EHarness.StartAsync();
        dir = h.NewProjectDir("shop");
        pid = await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tl", "lead"));
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "tl", "busy")).ExitCode);
    }

    public async ValueTask DisposeAsync()
    {
        if (tmuxStarted)
        {
            await TmuxAsync("kill-server");
        }
        if (h is not null)
        {
            await h.DisposeAsync();
        }
    }

    [Fact]
    public async Task B_in_the_console_blocks_within_the_window_and_the_feed_has_both_answers()
    {
        var ct = TestContext.Current.CancellationToken;
        // Outside the project's folder the console opens on the overview.
        await TmuxAsync("new-session", "-d", "-s", "console", "-x", "140", "-y", "30", "-c", h.NewProjectDir("elsewhere"),
            "env", "-u", "TEAM_AGENT", "-u", "AGENT_TEAM_RUNNER", "-u", "AGENT_TEAM_PROJECT", "-u", "AGENT_TEAM_SERVER",
            $"HOME={h.Home}", $"{CliEnvironment.HomeVariable}={Path.Combine(h.Home, ".agent-team")}", TeamExecutable, "console");
        tmuxStarted = true;
        await PaneWhenAsync(s => s.Contains("shop  online", StringComparison.Ordinal));

        var asked = await AskAsync(undoSeconds: 30);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var agent = PollUntilClosedAsync(asked.Id, stop.Token);
        var approved = await h.TeamAsync(dir, "--as", "tl", "permission", "approve", asked.Id, "--reason", "part of the task");
        Assert.True(approved.ExitCode == 0, approved.Error);

        var clock = Stopwatch.StartNew();
        var screen = await PaneWhenAsync(s => s.Contains("[b] 0:", StringComparison.Ordinal));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"SC-004: shown after {clock.Elapsed}");
        Assert.Contains("shop · dev-1: \"Bash\", input command=\"make all\"", screen, StringComparison.Ordinal);
        Assert.Contains("tl: part of the task", screen, StringComparison.Ordinal);
        Assert.False(agent.IsCompleted, "nothing runs while the window is open");
        await TmuxAsync("send-keys", "-t", "console", "b");
        await PaneWhenAsync(s => s.Contains("Blocked dev-1 (Bash): the action will not run.", StringComparison.Ordinal));

        var final = await agent.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(PermissionState.Blocked, final.State);
        Assert.Contains("human blocked", final.Message, StringComparison.Ordinal);

        await TmuxAsync("send-keys", "-t", "console", "1");
        await PaneWhenAsync(s => s.Contains("FOR YOU (0)", StringComparison.Ordinal) && !s.Contains("LEAD APPROVED", StringComparison.Ordinal));
        await TmuxAsync("send-keys", "-t", "console", "f");
        await PaneWhenAsync(s => s.Contains("tl approved dev-1 [blocked]: part of the task", StringComparison.Ordinal)
            && s.Contains("human blocked dev-1", StringComparison.Ordinal));
    }

    private async Task<PermissionDto> AskAsync(int undoSeconds)
    {
        using var http = h.Http(h.Token(pid, "dev-1"));
        var res = await http.PostAsJsonAsync(Routes.Fill(Routes.Permissions, ("projectId", pid)), new CreatePermissionRequest
        {
            Tool = "Bash", Request = "tool \"Bash\", input command=\"make all\", in \"/w/shop\"", Route = PermissionRoute.Lead,
            Reason = "not covered by a rule", UndoSeconds = undoSeconds,
        }, TeamJson.Options);
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        return await E2EHarness.ReadAsync<PermissionDto>(res);
    }

    private async Task<PermissionDto> PollUntilClosedAsync(string id, CancellationToken ct)
    {
        using var http = h.Http(h.Token(pid, "dev-1"));
        while (true)
        {
            var p = (await http.GetFromJsonAsync<PermissionDto>(Routes.Fill(Routes.Permission, ("projectId", pid), ("permissionId", id)), TeamJson.Options, ct))!;
            if (p.State is PermissionState.Allowed or PermissionState.Denied or PermissionState.Blocked)
            {
                return p;
            }
            await Task.Delay(500, ct);
        }
    }

    private async Task<string> PaneWhenAsync(Func<string, bool> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        var last = "";
        while (DateTime.UtcNow < deadline)
        {
            last = await TmuxAsync("capture-pane", "-p", "-t", "console");
            if (condition(last))
            {
                return last;
            }
            await Task.Delay(50);
        }
        Assert.Fail($"the pane never matched:\n{last}");
        return last;
    }

    private async Task<string> TmuxAsync(params string[] args)
    {
        // Own server and config: the pane stays after the console exits, so a crash is visible in the capture.
        var config = Path.Combine(h.Root, "tmux.conf");
        if (!File.Exists(config))
        {
            await File.WriteAllTextAsync(config, "set -g remain-on-exit on\n");
        }
        var info = new ProcessStartInfo("tmux", ["-f", config, "-L", socket, .. args])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        using var process = Process.Start(info)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await errors;
        await process.WaitForExitAsync();
        return output;
    }
}
