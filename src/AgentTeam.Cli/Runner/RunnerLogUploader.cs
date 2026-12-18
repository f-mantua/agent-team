using System.Globalization;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// 007 (research R7): sends the runner's own log to the server so the board can show it live. <see cref="Add"/> never
/// blocks (the runner calls it for every log entry, turn or not); a background loop (<see cref="RunAsync"/>) sends the
/// readable lines in batches of at most 200 every 500 ms, keeps at most 1000 waiting (the oldest beyond that are
/// dropped and reported as a gap in their place), retries with a growing wait when the server is away, and switches itself off when the
/// server has no runner-log endpoint (a 1.1 server). Raw CLI JSON is never sent, only the text `team logs` shows.
/// </summary>
public sealed class RunnerLogUploader(
    TimeProvider time,
    DateTimeOffset runnerStartedAt,
    Func<RunnerLogUploadRequest, CancellationToken, Task> send,
    Func<string, string?>? describeCli,
    Action<string, JsonObject?> logEvent)
{
    public const int MaxBatch = RunnerLogUploadRequest.MaxLines;
    public const int QueueLimit = 1000;
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    private readonly Lock gate = new();
    /// <summary>A waiting line, or (Line null) a marker for <see cref="Gap"/> lines dropped at that place of the stream.</summary>
    private sealed class Entry(RunnerLogLineDto? line, int gap = 0)
    {
        public RunnerLogLineDto? Line { get; } = line;
        public int Gap { get; set; } = gap;
    }

    private readonly List<Entry> queue = [];
    private int queuedLines;
    private int inFlight; // leading entries of the batch being sent: never touched until it is done
    private readonly Dictionary<int, RunnerTurnDto> pendingTurns = [];
    private readonly Dictionary<int, DateTimeOffset> turnStarts = [];
    private readonly SemaphoreSlim signal = new(0, int.MaxValue);
    private volatile bool disabled;
    private volatile bool lastFailed;

    /// <summary>True once the server showed it has no runner-log endpoint: nothing more is sent.</summary>
    public bool Disabled => disabled;

    /// <summary>One entry of log.jsonl, as the runner wrote it. Cheap, never waits, never throws.</summary>
    public void Add(JsonObject entry)
    {
        if (disabled)
        {
            return;
        }
        try
        {
            var text = RunnerEventText.Describe(entry, describeCli);
            var at = DateTimeOffset.TryParse((string?)entry["ts"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts)
                ? ts.ToUniversalTime()
                : time.GetUtcNow();
            var kind = (string?)entry["kind"];
            lock (gate)
            {
                if (kind == "runner")
                {
                    TrackTurn(entry, at);
                }
                if (text is not null)
                {
                    if (queuedLines >= QueueLimit)
                    {
                        DropOldest(); // research R7: the oldest waiting lines go, the recent ones are what the board wants
                    }
                    queue.Add(new Entry(new RunnerLogLineDto
                    {
                        At = at,
                        Turn = entry["turn"] is JsonValue t && t.TryGetValue<int>(out var turn) ? turn : null,
                        Kind = kind == "runner" ? RunnerLogKind.Runner : RunnerLogKind.Cli,
                        Text = text,
                    }));
                    queuedLines++;
                }
            }
            if (signal.CurrentCount == 0)
            {
                signal.Release();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A line that cannot be read is not worth stopping the runner for.
        }
    }

    /// <summary>Drops the oldest line that is not part of the batch being sent and records the loss in place (called under the gate).</summary>
    private void DropOldest()
    {
        var i = inFlight;
        while (i < queue.Count && queue[i].Line is null)
        {
            i++;
        }
        if (i >= queue.Count)
        {
            return;
        }
        queue.RemoveAt(i);
        queuedLines--;
        if (i - 1 >= inFlight && queue[i - 1].Line is null)
        {
            queue[i - 1].Gap++;
        }
        else if (i < queue.Count && queue[i].Line is null)
        {
            queue[i].Gap++;
        }
        else
        {
            queue.Insert(i, new Entry(null, 1));
        }
    }

    private void TrackTurn(JsonObject entry, DateTimeOffset at)
    {
        if (entry["turn"] is not JsonValue t || !t.TryGetValue<int>(out var turn))
        {
            return;
        }
        switch ((string?)entry["event"])
        {
            case "turn_start":
                turnStarts[turn] = at;
                pendingTurns[turn] = new RunnerTurnDto { Turn = turn, StartedAt = at };
                break;
            case "turn_end":
                var duration = entry["durationMs"] is JsonValue d && d.TryGetValue<long>(out var ms) ? TimeSpan.FromMilliseconds(ms) : TimeSpan.Zero;
                var started = turnStarts.TryGetValue(turn, out var s) ? s : at - duration;
                pendingTurns[turn] = new RunnerTurnDto
                {
                    Turn = turn,
                    StartedAt = started,
                    EndedAt = at,
                    Outcome = (string?)entry["outcome"],
                    ExitCode = entry["exitCode"] is JsonValue e && e.TryGetValue<int>(out var code) ? code : null,
                    CostUsd = entry["costUsd"] is JsonValue c
                        && (c.TryGetValue<decimal>(out var cost) || (c.TryGetValue<double>(out var asDouble) && (cost = decimal.Parse(asDouble.ToString("R", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture)) >= 0))
                        ? cost
                        : null,
                };
                turnStarts.Remove(turn);
                break;
        }
    }

    /// <summary>The background loop: wait for something to send, let a batch gather, send. Ends when <paramref name="ct"/> is canceled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!disabled)
            {
                await signal.WaitAsync(ct);
                await Task.Delay(Window, time, ct);
                await DrainAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The runner is stopping.
        }
    }

    /// <summary>Best effort at the end of the runner: sends what is waiting, for at most <paramref name="limit"/>. Not while <see cref="RunAsync"/> runs.</summary>
    public async Task FlushAsync(TimeSpan limit, CancellationToken ct)
    {
        if (disabled || lastFailed)
        {
            return; // the server is away or has no endpoint: a wait at the end of the runner would only delay stopping
        }
        // The wall clock, not the runner's TimeProvider: a fake clock never ends this.
        using var timeout = new CancellationTokenSource(limit, TimeProvider.System);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            await DrainAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task DrainAsync(CancellationToken ct)
    {
        var backoff = FirstBackoff;
        var failing = false;
        while (!disabled)
        {
            RunnerLogUploadRequest request;
            RunnerTurnDto[] turnsSent;
            int taken;
            int lineCount;
            lock (gate)
            {
                if (queue.Count == 0 && pendingTurns.Count == 0)
                {
                    return;
                }
                // A batch is: an optional gap marker, then lines up to the next marker or MaxBatch (the gap of a request is
                // "lines lost before these ones", so a later marker starts the next request).
                var gap = 0;
                var pos = 0;
                if (queue.Count > 0 && queue[0].Line is null)
                {
                    gap = queue[0].Gap;
                    pos = 1;
                }
                var batch = new List<RunnerLogLineDto>();
                while (pos < queue.Count && queue[pos].Line is { } line && batch.Count < MaxBatch)
                {
                    batch.Add(line);
                    pos++;
                }
                taken = pos;
                lineCount = batch.Count;
                inFlight = taken;
                turnsSent = [.. pendingTurns.Values.OrderBy(t => t.Turn).TakeLast(50)];
                request = new RunnerLogUploadRequest
                {
                    RunnerStartedAt = runnerStartedAt,
                    Gap = gap,
                    Lines = batch,
                    Turns = turnsSent,
                };
            }
            try
            {
                await send(request, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                lock (gate)
                {
                    inFlight = 0;
                }
                throw;
            }
            catch (Exception ex) when (IsOldServer(ex))
            {
                Disable("the server has no runner-log endpoint (protocol older than 1.2)");
                return;
            }
            catch (Exception)
            {
                lock (gate)
                {
                    inFlight = 0;
                }
                failing = true;
                lastFailed = true;
                await Task.Delay(backoff, time, ct);
                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
                continue;
            }
            lock (gate)
            {
                queue.RemoveRange(0, taken);
                queuedLines -= lineCount;
                inFlight = 0;
                foreach (var sent in turnsSent)
                {
                    if (pendingTurns.TryGetValue(sent.Turn, out var now) && ReferenceEquals(now, sent))
                    {
                        pendingTurns.Remove(sent.Turn);
                    }
                }
            }
            backoff = FirstBackoff;
            lastFailed = false;
            if (failing)
            {
                failing = false;
                logEvent("log_upload", new JsonObject { ["state"] = "resumed", ["reason"] = "server reachable again" });
            }
        }
    }

    /// <summary>An old server answers an unknown route with a plain 404 (no error body), a new one never does for this route.</summary>
    private static bool IsOldServer(Exception ex) =>
        ex is CliException { Code: ErrorCodes.ValidationError, Details: { } details }
        && details["status"] is JsonValue s && s.TryGetValue<int>(out var status) && status == 404;

    private void Disable(string reason)
    {
        disabled = true;
        lock (gate)
        {
            queue.Clear();
            pendingTurns.Clear();
            queuedLines = 0;
            inFlight = 0;
        }
        logEvent("log_upload", new JsonObject { ["state"] = "disabled", ["reason"] = reason });
    }
}
