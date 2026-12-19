using System.Text.Json.Nodes;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Runner;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T027: the agent view's log, through T-17's RunnerLog and RunnerEventText (same lines as `team logs -f`).</summary>
public sealed class AgentLogTests : IAsyncLifetime
{
    static readonly DateTimeOffset T0 = new(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

    CliHarness h = null!;
    RunnerFiles files = null!;
    readonly FakeTimeProvider time = new(T0);
    int turn;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        files = RunnerFiles.For(h.Dirs.DataDir, pid, "be-dev", time);
        files.EnsureDirectory();
        files.WriteAgent(new RunnerAgent(pid, "http://127.0.0.1:5199",
            new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = h.Dirs.Project }));
    }

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    static string Recorded(string name) => Path.Combine(AppContext.BaseDirectory, "Runner", "Recorded", name);

    void LogTurn(string recording)
    {
        turn++;
        files.LogEvent("turn_start", new JsonObject { ["turn"] = turn, ["messages"] = new JsonArray("01A"), ["args"] = new JsonArray("-p", "hi") });
        time.Advance(TimeSpan.FromSeconds(1));
        foreach (var line in File.ReadAllLines(Recorded(recording)))
        {
            files.LogCli(turn, line, stderr: false);
            time.Advance(TimeSpan.FromSeconds(1));
        }
        files.LogEvent("turn_end", new JsonObject { ["turn"] = turn, ["exitCode"] = 0, ["outcome"] = "ok", ["durationMs"] = 1200 });
        time.Advance(TimeSpan.FromSeconds(1));
    }

    static List<string> Lines(string output) => [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'))];

    [Fact]
    public async Task The_readable_lines_are_the_ones_team_logs_prints()
    {
        LogTurn("claude-first-turn.jsonl");
        LogTurn("claude-turn-permission-denied.jsonl");
        var log = new AgentLog(files);

        Assert.True(log.Poll());
        var logs = await h.RunAsync("logs", "be-dev");

        Assert.Equal(0, logs.ExitCode);
        Assert.Equal(Lines(logs.Out), log.Lines(raw: false));
    }

    [Fact]
    public void New_lines_appear_at_the_next_poll_and_a_poll_without_news_says_so()
    {
        LogTurn("claude-first-turn.jsonl");
        var log = new AgentLog(files);
        log.Poll();
        var before = log.Lines(raw: false).Count;

        Assert.False(log.Poll());
        LogTurn("claude-first-turn.jsonl");
        Assert.True(log.Poll());

        Assert.True(log.Lines(raw: false).Count > before);
        Assert.Contains(log.Lines(raw: false), l => l.Contains("turn 2 started", StringComparison.Ordinal));
    }

    [Fact]
    public void A_rotation_keeps_following_the_new_file()
    {
        LogTurn("claude-first-turn.jsonl");
        var log = new AgentLog(files);
        log.Poll();

        File.Move(files.LogPath, files.RotatedLogPath);
        LogTurn("claude-turn-permission-denied.jsonl");

        Assert.True(log.Poll());
        Assert.Contains(log.Lines(raw: false), l => l.Contains("turn 2 ended: ok", StringComparison.Ordinal));
        Assert.Single(log.Lines(raw: false), l => l.Contains("turn 1 started", StringComparison.Ordinal));
    }

    [Fact]
    public void Raw_mode_shows_the_json_lines_escaped_on_one_line()
    {
        files.LogCli(1, "{\"type\":\"text\",\"text\":\"evil " + (char)0x1b + "]0;pwned" + (char)7 + "\\nnext\"}", stderr: false);
        var log = new AgentLog(files);
        log.Poll();

        var raw = Assert.Single(log.Lines(raw: true));

        Assert.StartsWith("{", raw, StringComparison.Ordinal);
        Assert.DoesNotContain((char)0x1b, raw);
        Assert.DoesNotContain((char)7, raw);
        Assert.DoesNotContain('\n', raw);
    }

    [Fact]
    public void Only_the_newest_lines_are_kept()
    {
        for (var i = 0; i < AgentLog.MaxLines + 10; i++)
        {
            files.LogEvent("note", new JsonObject { ["n"] = i });
        }
        var log = new AgentLog(files);
        log.Poll();

        Assert.Equal(AgentLog.MaxLines, log.Lines(raw: true).Count);
        Assert.Contains("\"n\":" + (AgentLog.MaxLines + 9), log.Lines(raw: true)[^1], StringComparison.Ordinal);
    }
}
