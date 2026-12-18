using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>007 T022 (research R7): the runner's log upload batches, never blocks, backs off and switches itself off for an old server.</summary>
public class RunnerLogUploaderTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private sealed class Rig : IAsyncDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly object gate = new();

        public Rig(Func<RunnerLogUploadRequest, int, Task>? onSend = null)
        {
            OnSend = onSend;
            Uploader = new RunnerLogUploader(Time, Start, SendAsync, describeCli: null, (name, fields) =>
            {
                lock (gate)
                {
                    Events.Add((name, fields));
                }
            });
            Run = Uploader.RunAsync(stop.Token);
        }

        public FakeTimeProvider Time { get; } = new(Start);
        public RunnerLogUploader Uploader { get; }
        public Task Run { get; }
        public Func<RunnerLogUploadRequest, int, Task>? OnSend { get; set; }
        public List<(DateTimeOffset At, RunnerLogUploadRequest Request)> Sent { get; } = [];
        public List<(string Name, JsonObject? Fields)> Events { get; } = [];
        private int attempts;

        public int Attempts => Volatile.Read(ref attempts);

        private async Task SendAsync(RunnerLogUploadRequest request, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref attempts);
            if (OnSend is not null)
            {
                await OnSend(request, n).WaitAsync(ct);
            }
            lock (gate)
            {
                Sent.Add((Time.GetUtcNow(), request));
            }
        }

        public int SentCount
        {
            get
            {
                lock (gate)
                {
                    return Sent.Count;
                }
            }
        }

        /// <summary>Moves the fake clock in small steps, letting the background loop run, until the condition holds.</summary>
        public async Task UntilAsync(Func<bool> condition, TimeSpan? step = null)
        {
            for (var i = 0; i < 3000 && !condition(); i++)
            {
                Time.Advance(step ?? TimeSpan.FromMilliseconds(100));
                await Task.Delay(1, TestContext.Current.CancellationToken);
            }
            Assert.True(condition(), "the condition was not reached");
        }

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            try
            {
                await Run.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException)
            {
            }
            stop.Dispose();
        }
    }

    private static JsonObject Cli(int turn, string line, bool stderr = false) =>
        new() { ["ts"] = Start.ToString("O"), ["kind"] = stderr ? "cli_err" : "cli", ["turn"] = turn, ["line"] = line };

    private static JsonObject Event(string name, JsonObject? fields = null, DateTimeOffset? at = null)
    {
        var entry = new JsonObject { ["ts"] = (at ?? Start).ToString("O"), ["kind"] = "runner", ["event"] = name };
        foreach (var (k, v) in fields ?? [])
        {
            entry[k] = v?.DeepClone();
        }
        return entry;
    }

    [Fact]
    public async Task Lines_are_sent_together_after_the_batch_window_with_the_readable_text()
    {
        await using var rig = new Rig();
        rig.Uploader.Add(Cli(1, "first"));
        rig.Uploader.Add(Cli(1, "oops", stderr: true));
        rig.Uploader.Add(Event("waiting"));

        rig.Time.Advance(TimeSpan.FromMilliseconds(300));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(0, rig.SentCount); // the window has not passed
        await rig.UntilAsync(() => rig.SentCount > 0);

        var request = Assert.Single(rig.Sent).Request;
        Assert.Equal(Start, request.RunnerStartedAt);
        Assert.Equal(0, request.Gap);
        Assert.Equal(["first", "stderr: oops", "waiting"], request.Lines.Select(l => l.Text));
        Assert.Equal([RunnerLogKind.Cli, RunnerLogKind.Cli, RunnerLogKind.Runner], request.Lines.Select(l => l.Kind));
        Assert.Equal([1, 1, (int?)null], request.Lines.Select(l => l.Turn));
        Assert.Equal(Start, request.Lines[0].At);
    }

    [Fact]
    public async Task At_most_200_lines_go_in_one_call()
    {
        await using var rig = new Rig();
        for (var i = 0; i < 450; i++)
        {
            rig.Uploader.Add(Cli(1, $"line {i}"));
        }

        await rig.UntilAsync(() => rig.SentCount >= 3);

        Assert.Equal([200, 200, 50], rig.Sent.Select(s => s.Request.Lines.Count));
        Assert.Equal(Enumerable.Range(0, 450).Select(i => $"line {i}"), rig.Sent.SelectMany(s => s.Request.Lines).Select(l => l.Text));
    }

    [Fact]
    public async Task Entries_with_nothing_to_show_are_not_uploaded()
    {
        await using var rig = new Rig();
        rig.Uploader.Add(Cli(1, "Skipped workspace MCP servers (folder not trusted)"));
        rig.Uploader.Add(new JsonObject { ["ts"] = Start.ToString("O"), ["kind"] = "other" });
        rig.Uploader.Add(Cli(1, "kept"));

        await rig.UntilAsync(() => rig.SentCount > 0);

        Assert.Equal(["kept"], Assert.Single(rig.Sent).Request.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task Turn_start_and_end_become_turn_summaries()
    {
        await using var rig = new Rig();
        rig.Uploader.Add(Event("turn_start", new JsonObject { ["turn"] = 3, ["messages"] = new JsonArray("m1") }, Start));
        await rig.UntilAsync(() => rig.SentCount >= 1);
        rig.Uploader.Add(Event("turn_end",
            new JsonObject { ["turn"] = 3, ["exitCode"] = 0, ["outcome"] = "ok", ["durationMs"] = 90000, ["costUsd"] = 0.12 }, Start.AddSeconds(90)));
        await rig.UntilAsync(() => rig.SentCount >= 2);

        var started = Assert.Single(rig.Sent[0].Request.Turns);
        Assert.Equal(3, started.Turn);
        Assert.Equal(Start, started.StartedAt);
        Assert.Null(started.EndedAt);
        Assert.Null(started.Outcome);
        var ended = Assert.Single(rig.Sent[1].Request.Turns);
        Assert.Equal(3, ended.Turn);
        Assert.Equal(Start, ended.StartedAt);
        Assert.Equal(Start.AddSeconds(90), ended.EndedAt);
        Assert.Equal("ok", ended.Outcome);
        Assert.Equal(0, ended.ExitCode);
        Assert.Equal(0.12m, ended.CostUsd);
    }

    [Fact]
    public async Task A_failed_call_is_retried_with_a_growing_wait_and_nothing_is_lost()
    {
        await using var rig = new Rig((_, n) => n <= 3 ? throw new CliException(ErrorCodes.ServerUnreachable, "down") : Task.CompletedTask);
        rig.Uploader.Add(Cli(1, "important"));

        await rig.UntilAsync(() => rig.SentCount > 0, TimeSpan.FromMilliseconds(50));

        Assert.Equal(["important"], Assert.Single(rig.Sent).Request.Lines.Select(l => l.Text));
        Assert.Equal(4, rig.Attempts);
        Assert.False(rig.Uploader.Disabled);
        // 0.5 s window, then waits of 1 s, 2 s and 4 s between the four attempts.
        Assert.True(rig.Sent[0].At - Start >= TimeSpan.FromSeconds(7.5), $"sent at {rig.Sent[0].At - Start}");
    }

    [Fact]
    public async Task The_queue_is_bounded_and_the_lines_lost_are_reported_as_a_gap_when_the_server_is_back()
    {
        var down = true;
        await using var rig = new Rig((_, _) => down ? throw new CliException(ErrorCodes.ServerUnreachable, "down") : Task.CompletedTask);
        for (var i = 0; i < 1500; i++)
        {
            rig.Uploader.Add(Cli(1, $"line {i}"));
        }
        await rig.UntilAsync(() => rig.Attempts >= 1, TimeSpan.FromMilliseconds(100));
        down = false;

        await rig.UntilAsync(() => rig.Sent.Sum(s => s.Request.Lines.Count) >= 1000, TimeSpan.FromSeconds(1));

        // Research R7: when the queue is full the OLDEST go; the gap comes first, then the recent lines in order.
        Assert.Equal(500, rig.Sent[0].Request.Gap);
        Assert.All(rig.Sent.Skip(1), s => Assert.Equal(0, s.Request.Gap));
        Assert.Equal(1000, rig.Sent.Sum(s => s.Request.Lines.Count));
        Assert.Equal("line 500", rig.Sent[0].Request.Lines[0].Text);
        Assert.Equal("line 1499", rig.Sent.SelectMany(s => s.Request.Lines).Last().Text);
    }

    /// <summary>pr-reviewer 007 (5): lines of a batch being sent stay where they are; the gap goes after them, before the recent lines.</summary>
    [Fact]
    public async Task Lines_dropped_while_a_batch_is_in_flight_keep_their_place_the_gap_follows_the_batch_and_precedes_the_recent_lines()
    {
        var release = new TaskCompletionSource();
        await using var rig = new Rig((_, n) => n == 1 ? release.Task : Task.CompletedTask);
        for (var i = 0; i < 300; i++)
        {
            rig.Uploader.Add(Cli(1, $"line {i}"));
        }
        await rig.UntilAsync(() => rig.Attempts >= 1, TimeSpan.FromMilliseconds(100)); // batch of lines 0..199 in flight
        for (var i = 300; i < 1700; i++)
        {
            rig.Uploader.Add(Cli(1, $"line {i}")); // 1400 more: the queue (1000) overflows while the first batch is out
        }
        release.SetResult();

        await rig.UntilAsync(() => rig.Sent.Sum(s => s.Request.Lines.Count) >= 1000, TimeSpan.FromSeconds(1));

        // The stream the server stores: [batch 1 as sent] [gap n] [the newest lines up to line 1699], strictly in order.
        var stream = new List<string>();
        foreach (var (_, request) in rig.Sent)
        {
            if (request.Gap > 0)
            {
                stream.Add($"gap {request.Gap}");
            }
            stream.AddRange(request.Lines.Select(l => l.Text));
        }
        Assert.Equal("line 0", stream[0]);
        Assert.Equal("line 199", stream[199]);
        var gapAt = stream.FindIndex(s => s.StartsWith("gap ", StringComparison.Ordinal));
        Assert.Equal(200, gapAt); // right after the batch that was in flight
        var dropped = int.Parse(stream[gapAt][4..]);
        Assert.Equal($"line {200 + dropped}", stream[gapAt + 1]); // the first line after the gap is the first one that was kept
        Assert.Equal("line 1699", stream[^1]);
        Assert.Equal(1700, stream.Count - 1 + dropped); // every line is either sent or counted in the gap
        Assert.Single(stream, s => s.StartsWith("gap ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_404_from_an_old_server_switches_the_upload_off_and_logs_it_once()
    {
        await using var rig = new Rig((_, _) => throw new CliException(ErrorCodes.ValidationError, "HTTP 404", new JsonObject { ["status"] = 404 }));
        rig.Uploader.Add(Cli(1, "x"));

        await rig.UntilAsync(() => rig.Uploader.Disabled);
        rig.Uploader.Add(Cli(1, "y"));
        rig.Time.Advance(TimeSpan.FromMinutes(5));
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Assert.Equal(1, rig.Attempts);
        var logged = Assert.Single(rig.Events, e => e.Name == "log_upload");
        Assert.Equal("disabled", (string?)logged.Fields!["state"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)logged.Fields["reason"]));
    }

    [Fact]
    public async Task Recovering_after_an_outage_is_logged_as_resumed()
    {
        await using var rig = new Rig((_, n) => n == 1 ? throw new CliException(ErrorCodes.ServerUnreachable, "down") : Task.CompletedTask);
        rig.Uploader.Add(Cli(1, "x"));

        await rig.UntilAsync(() => rig.SentCount > 0);

        var logged = Assert.Single(rig.Events, e => e.Name == "log_upload");
        Assert.Equal("resumed", (string?)logged.Fields!["state"]);
    }

    [Fact]
    public async Task Adding_never_waits_for_the_server()
    {
        var never = new TaskCompletionSource();
        await using var rig = new Rig((_, _) => never.Task);

        var adding = Task.Run(() =>
        {
            for (var i = 0; i < 5000; i++)
            {
                rig.Uploader.Add(Cli(1, $"line {i}"));
            }
        }, TestContext.Current.CancellationToken);
        await rig.UntilAsync(() => rig.Attempts >= 1);

        await adding.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(0, rig.SentCount);
    }

    [Fact]
    public async Task Stopping_ends_the_loop_even_when_a_call_hangs()
    {
        var never = new TaskCompletionSource();
        var rig = new Rig((_, _) => never.Task);
        rig.Uploader.Add(Cli(1, "x"));
        await rig.UntilAsync(() => rig.Attempts >= 1);

        await rig.DisposeAsync();

        Assert.True(rig.Run.IsCompleted);
    }
}
