using System.Globalization;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests;

/// <summary>`team logs &lt;name&gt; [-f] [--raw] [--turns n]` (specs/005 contracts/cli.md, FR-019).</summary>
public class LogsCommandTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

    static string Recorded(string name) => Path.Combine(AppContext.BaseDirectory, "Runner", "Recorded", name);

    static string At(int seconds) =>
        T0.AddSeconds(seconds).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    sealed class Fixture : IAsyncDisposable
    {
        public required CliHarness H { get; init; }
        public required RunnerFiles Files { get; init; }
        public required FakeTimeProvider Time { get; init; }
        public int Turn { get; private set; }

        /// <summary>One turn in the log: start, the recorded CLI output, end; one second per line.</summary>
        public void LogTurn(string recording, string outcome = "ok")
        {
            Turn++;
            Files.LogEvent("turn_start", new JsonObject { ["turn"] = Turn, ["messages"] = new JsonArray("01A", "01B"), ["args"] = new JsonArray("-p", "hi") });
            Time.Advance(TimeSpan.FromSeconds(1));
            foreach (var line in File.ReadAllLines(Recorded(recording)))
            {
                Files.LogCli(Turn, line, stderr: false);
                Time.Advance(TimeSpan.FromSeconds(1));
            }
            Files.LogEvent("turn_end", new JsonObject { ["turn"] = Turn, ["exitCode"] = 0, ["outcome"] = outcome, ["durationMs"] = 5321 });
            Time.Advance(TimeSpan.FromSeconds(1));
        }

        public async ValueTask DisposeAsync() => await H.DisposeAsync();
    }

    static async Task<Fixture> StartAsync(string cli = "claude")
    {
        var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        var time = new FakeTimeProvider(T0);
        var files = RunnerFiles.For(h.Dirs.DataDir, pid, "be-dev", time);
        files.EnsureDirectory();
        files.WriteAgent(new RunnerAgent(pid, "http://127.0.0.1:5199", new AgentSpec { Name = "be-dev", Role = "dev", Cli = cli, Workdir = h.Dirs.Project }));
        return new Fixture { H = h, Files = files, Time = time };
    }

    [Fact]
    public async Task Logs_show_the_last_turn_as_readable_lines()
    {
        await using var f = await StartAsync();
        f.LogTurn("claude-first-turn.jsonl");
        f.LogTurn("claude-turn-permission-denied.jsonl");

        var res = await f.H.RunAsync("logs", "be-dev");

        Assert.Equal(0, res.ExitCode);
        // turn 1 takes seconds 0-4 (start, 3 lines, end); turn 2 starts at 5, its 8 lines at 6-13, ends at 14
        Assert.Equal([
            $"{At(5)}  turn 2 started (2 messages)",
            $"{At(7)}  tool Bash: echo hello > a.txt",
            $"{At(8)}  tool ok",
            $"{At(9)}  tool Bash: rm a.txt",
            $"{At(10)}  tool error: denied by spike",
            $"{At(12)}  say: The first command ran: `a.txt` was created with \"hello\" in it. The second command, `rm a.txt`, was blocked by the permission system (\"denied by spike\"), so `a.txt` is still in the working directory. T…",
            $"{At(13)}  result: success, est. API cost $0.18, 3 turns, 1 denied",
            $"{At(14)}  turn 2 ended: ok, exit 0, 5.3 s",
        ], Lines(res.Out));
    }

    [Fact]
    public async Task Turns_option_shows_more_turns()
    {
        await using var f = await StartAsync();
        f.LogTurn("claude-first-turn.jsonl");
        f.LogTurn("claude-first-turn.jsonl", outcome: "failed");

        var lines = Lines((await f.H.RunAsync("logs", "be-dev", "--turns", "2")).Out);

        Assert.Equal([
            $"{At(0)}  turn 1 started (2 messages)",
            $"{At(2)}  say: PONG",
            $"{At(3)}  result: success, est. API cost $0.08, 1 turn",
            $"{At(4)}  turn 1 ended: ok, exit 0, 5.3 s",
            $"{At(5)}  turn 2 started (2 messages)",
            $"{At(7)}  say: PONG",
            $"{At(8)}  result: success, est. API cost $0.08, 1 turn",
            $"{At(9)}  turn 2 ended: failed, exit 0, 5.3 s",
        ], lines);
    }

    [Fact]
    public async Task Copilot_turns_use_the_copilot_adapter()
    {
        await using var f = await StartAsync("copilot");
        f.LogTurn("copilot-first-turn.jsonl");

        var lines = Lines((await f.H.RunAsync("logs", "be-dev")).Out);

        Assert.Equal("say: PONG", lines[1][10..]);
        Assert.Equal("result: exit 0, 1 premium request", lines[2][10..]);
        Assert.Equal(4, lines.Count);
    }

    [Fact]
    public async Task Runner_events_and_stderr_are_shown_too()
    {
        await using var f = await StartAsync();
        f.Files.LogEvent("started");
        f.Files.LogEvent("turn_start", new JsonObject { ["turn"] = 1, ["messages"] = new JsonArray("01A"), ["args"] = new JsonArray() });
        f.Files.LogCli(1, "Error: boom\nsecond line", stderr: true);
        f.Files.LogEvent("permission", new JsonObject { ["questionId"] = "01Q", ["verdict"] = "allow", ["by"] = "human" });
        f.Files.LogEvent("backoff", new JsonObject { ["seconds"] = 30 });

        var lines = Lines((await f.H.RunAsync("logs", "be-dev")).Out).Select(l => l[10..]).ToList();

        Assert.Equal([
            "turn 1 started (1 message)",
            "stderr: Error: boom second line",
            "permission questionId=01Q verdict=allow by=human",
            "backoff seconds=30",
        ], lines);
    }

    [Fact]
    public async Task Copilot_untrusted_folder_notice_is_hidden_from_the_readable_view_and_kept_raw()
    {
        await using var f = await StartAsync("copilot");
        const string notice = "Skipped workspace MCP servers (.mcp.json) because the folder is not trusted";
        f.Files.LogEvent("turn_start", new JsonObject { ["turn"] = 1, ["messages"] = new JsonArray("01A"), ["args"] = new JsonArray("-p", "hi") });
        f.Files.LogCli(1, notice, stderr: true);
        f.Files.LogCli(1, notice, stderr: false);
        f.Files.LogCli(1, "a real warning", stderr: true);

        var readable = await f.H.RunAsync("logs", "be-dev");
        var raw = await f.H.RunAsync("logs", "be-dev", "--raw");

        Assert.DoesNotContain("Skipped workspace MCP servers", readable.Out, StringComparison.Ordinal);
        Assert.Contains("stderr: a real warning", readable.Out, StringComparison.Ordinal);
        Assert.Equal(2, Lines(raw.Out).Count(l => l.Contains("Skipped workspace MCP servers", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Without_turns_every_event_is_shown()
    {
        await using var f = await StartAsync();
        f.Files.LogEvent("started");
        f.Files.LogEvent("waiting");

        var lines = Lines((await f.H.RunAsync("logs", "be-dev")).Out).Select(l => l[10..]).ToList();

        Assert.Equal(["started", "waiting"], lines);
    }

    [Fact]
    public async Task Raw_prints_the_recorded_json_lines_of_the_selected_turns()
    {
        await using var f = await StartAsync();
        f.LogTurn("claude-first-turn.jsonl");
        f.LogTurn("claude-first-turn.jsonl");

        var res = await f.H.RunAsync("logs", "be-dev", "--raw");

        var all = File.ReadAllLines(f.Files.LogPath);
        Assert.Equal(all[5..], Lines(res.Out));
        Assert.Equal("turn_start", (string?)JsonNode.Parse(Lines(res.Out)[0])!["event"]);
    }

    [Fact]
    public async Task Logs_read_the_rotated_file_too()
    {
        await using var f = await StartAsync();
        f.LogTurn("claude-first-turn.jsonl");
        File.Move(f.Files.LogPath, f.Files.RotatedLogPath);
        f.LogTurn("claude-first-turn.jsonl");

        var lines = Lines((await f.H.RunAsync("logs", "be-dev", "--turns", "2")).Out);

        Assert.Equal(8, lines.Count);
        Assert.EndsWith("turn 1 started (2 messages)", lines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Follow_prints_new_lines_until_canceled()
    {
        await using var f = await StartAsync();
        f.LogTurn("claude-first-turn.jsonl");
        var env = f.H.Environment() with { PollInterval = TimeSpan.FromMilliseconds(10) };

        using var run = Cli.Start(env, ["logs", "be-dev", "-f"]);
        await run.WaitForOutputAsync("turn 1 ended");
        f.Files.LogEvent("turn_start", new JsonObject { ["turn"] = 2, ["messages"] = new JsonArray("01C") });
        f.Files.LogCli(2, """{"type":"assistant","message":{"content":[{"type":"text","text":"working on it"}]}}""", stderr: false);
        await run.WaitForOutputAsync("say: working on it");
        run.Cancel();
        var res = await run.Completion;

        Assert.Equal(0, res.ExitCode);
        Assert.Contains("turn 2 started (1 message)", res.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Follow_starts_on_an_empty_log_and_survives_rotation()
    {
        await using var f = await StartAsync();
        var env = f.H.Environment() with { PollInterval = TimeSpan.FromMilliseconds(10) };

        using var run = Cli.Start(env, ["logs", "be-dev", "-f"]);
        await Task.Delay(50);
        f.Files.LogEvent("started");
        await run.WaitForOutputAsync("started");
        File.Move(f.Files.LogPath, f.Files.RotatedLogPath);
        f.Files.LogEvent("waiting");
        await run.WaitForOutputAsync("waiting");
        run.Cancel();

        Assert.Equal(0, (await run.Completion).ExitCode);
    }

    [Fact]
    public async Task An_agent_without_a_runner_is_agent_not_found()
    {
        await using var f = await StartAsync();

        var res = await f.H.RunAsync("logs", "nobody");

        Assert.NotEqual(0, res.ExitCode);
        Assert.Contains("agent_not_found", res.Error, StringComparison.Ordinal);
        Assert.Contains("team up nobody", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Turns_must_be_positive()
    {
        await using var f = await StartAsync();

        var res = await f.H.RunAsync("logs", "be-dev", "--turns", "0");

        Assert.Equal(2, res.ExitCode);
        Assert.Contains("validation_error", res.Error, StringComparison.Ordinal);
    }

    static List<string> Lines(string output) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();

    [Fact]
    public async Task Runner_event_names_and_fields_are_flattened()
    {
        await using var f = await StartAsync();
        f.Files.AppendLog(new JsonObject { ["ts"] = "2026-12-11T20:00:00.0000000Z", ["kind"] = "runner", ["event"] = "evil\u001b[2J\nline", ["k\u202E"] = "v\r\nw" });

        var lines = Lines((await f.H.RunAsync("logs", "be-dev")).Out).Select(l => l[10..]).ToList();

        Assert.Equal(["evil [2J line k=v w"], lines);
    }
}
