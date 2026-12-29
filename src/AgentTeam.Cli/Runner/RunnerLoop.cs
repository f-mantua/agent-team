using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Cli.Runner;

/// <summary>How the runner ended: stopped on request, failed (FR-010), or not started because another runner holds the lock.</summary>
public enum RunnerExit
{
    Stopped,
    Failed,
    AlreadyRunning,

    /// <summary><see cref="RunnerLoopOptions.Admit"/> refused the start (wider permissions not confirmed): nothing written.</summary>
    NotAdmitted,
}

/// <summary>The runner's timings: the spec values by default (FR-010..FR-014); tests scale them down.</summary>
public sealed record RunnerTimings
{
    /// <summary>Wait before retrying a failed turn, by failure number (the last value repeats).</summary>
    public IReadOnlyList<TimeSpan> TurnBackoff { get; init; } = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2)];

    /// <summary>Wait before trying an unreachable server again (the last value repeats).</summary>
    public IReadOnlyList<TimeSpan> ServerBackoff { get; init; } = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(8)];

    /// <summary>Consecutive failed turns after which the runner stops in state failed.</summary>
    public int MaxConsecutiveFailures { get; init; } = 3;

    /// <summary>Window of <see cref="AgentSpec.MaxTurnsPerHour"/>.</summary>
    public TimeSpan RateWindow { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>Unit of <see cref="AgentSpec.TurnTimeoutMinutes"/>.</summary>
    public TimeSpan TurnTimeoutUnit { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How often the stop and interrupt files are checked.</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Longest single long-poll on the inbox.</summary>
    public TimeSpan WaitPerCall { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Unit of <see cref="AgentSpec.PermissionTimeoutMinutes"/>: the longest the turn clock pauses for one question.</summary>
    public TimeSpan PermissionTimeoutUnit { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>After a turn interrupted by `attach --now`: how long the runner leaves the session lock to attach.</summary>
    public TimeSpan AttachYield { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan AttachRefresh { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan AttachNotice { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// 010 research R5: how often a turn shows the server a sign of life. Well under PermissionService.TurnSilence, after
    /// which a lead in a turn no longer counts as there.
    /// </summary>
    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(10);
}

public sealed record RunnerLoopOptions
{
    public required RunnerFiles Files { get; init; }

    /// <summary>Project, server and agent (written to agent.json for `team permit`).</summary>
    public required RunnerAgent Agent { get; init; }

    public required ICliAdapter Adapter { get; init; }
    public required IProcessHost Host { get; init; }

    /// <summary>Joins (or resumes) the agent and returns a client with its token.</summary>
    public required Func<CancellationToken, Task<TeamApiClient>> Connect { get; init; }

    public required string TeamExecutable { get; init; }
    public required string CliExecutable { get; init; }
    public string? CliVersion { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public RunnerTimings Timings { get; init; } = new();
    public int Pid { get; init; } = Environment.ProcessId;

    /// <summary>
    /// Called under runner.lock with the previous state, before anything is written: false refuses the start
    /// (direct `run-agent` checks wider permissions here, PR #14).
    /// </summary>
    public Func<RunnerState?, bool>? Admit { get; init; }
}

/// <summary>
/// One agent's runner (specs/005 FR-006..FR-014, contracts/runner.md): waits for messages in-process, runs one
/// headless turn of the agent's CLI per batch of messages on the agent's own session, and waits again.
/// </summary>
public sealed class RunnerLoop(RunnerLoopOptions options)
{
    enum TurnEnd
    {
        Done,
        Stop,
        Failed,
    }

    enum CancelReason
    {
        None,
        Interrupt,
        StopNow,
        Timeout,
    }

    readonly RunnerFiles files = options.Files;
    readonly AgentSpec agent = options.Agent.Agent;
    readonly string projectId = options.Agent.ProjectId;
    readonly RunnerTimings timings = options.Timings;
    readonly TimeProvider time = options.Time;

    RunnerState state = null!;
    DateTimeOffset startedAt;
    int turnNumber;
    int serverFailures;
    bool reconnected;
    long? attachInterruptedAt;
    TeamApiClient? api;
    /// <summary>
    /// Ids this runner has already dealt with: given to a turn's prompt, or acked as a permit answer. A later inbox read
    /// that still shows them (not acked yet) must not deliver them again.
    /// </summary>
    readonly HashSet<string> deliveredToTurn = new(StringComparer.Ordinal);
    /// <summary>Messages of the last batch that did not fit its prompt: the next turn, without waiting.</summary>
    List<MessageDto> carried = [];

    /// <summary>Unacknowledged messages read per recovery turn (the server's largest inbox page).</summary>
    const int RecoveryPage = 500;

    public async Task<RunnerExit> RunAsync(CancellationToken ct)
    {
        files.EnsureDirectory();
        using var runnerLock = files.TryLockRunner();
        if (runnerLock is null)
        {
            return RunnerExit.AlreadyRunning;
        }
        try
        {
            return await RunLockedAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The process is shutting down (Ctrl+C on run-agent): stop as if asked to.
            Stop();
            return RunnerExit.Stopped;
        }
        catch (Exception ex)
        {
            // Nothing escapes: a server error that survived a reconnect, or anything unexpected, ends in failed.
            if (state is null)
            {
                throw;
            }
            Save(state with { TurnInProgress = false, LastError = AdapterText.OneLine(ex.Message) });
            await FailAsync(CancellationToken.None);
            return RunnerExit.Failed;
        }
        finally
        {
            api?.Dispose();
        }
    }

    /// <summary>
    /// 007: the log upload runs beside the loop and never holds it: entries are handed over without waiting, the sending is
    /// a background task, and at the end only a short best-effort flush is made.
    /// </summary>
    async Task<RunnerExit> RunLockedAsync(CancellationToken ct)
    {
        var uploader = new RunnerLogUploader(time, time.GetUtcNow(), UploadLogAsync, options.Adapter.Describe,
            (name, fields) => files.LogEvent(name, fields));
        using var uploading = new CancellationTokenSource();
        files.LogObserver = uploader.Add;
        var sending = uploader.RunAsync(uploading.Token);
        try
        {
            return await RunLockedCoreAsync(ct);
        }
        finally
        {
            await uploading.CancelAsync();
            await sending;
            await uploader.FlushAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
            files.LogObserver = null;
        }
    }

    Task UploadLogAsync(RunnerLogUploadRequest request, CancellationToken ct) =>
        api is { } current
            ? current.UploadRunnerLogAsync(projectId, agent.Name, request, ct)
            : throw new CliException(ErrorCodes.ServerUnreachable, "not connected yet");

    async Task<RunnerExit> RunLockedCoreAsync(CancellationToken ct)
    {
        startedAt = time.GetUtcNow();
        var previous = files.ReadState();
        var cliChanged = previous is not null && !string.Equals(previous.Cli, agent.Cli, StringComparison.Ordinal);
        if (options.Admit is { } admit && !admit(previous))
        {
            return RunnerExit.NotAdmitted;
        }
        state = new RunnerState
        {
            Agent = agent.Name,
            ProjectId = projectId,
            Cli = agent.Cli,
            CliVersion = options.CliVersion,
            Pid = options.Pid,
            State = RunnerStatus.Starting,
            Since = startedAt,
            // Another CLI has no such session (PR #14 item 12): a confirmed cli change starts a new one.
            // A CLI that chooses its own session id (Codex) has none until its first turn reports it (008 research R1).
            SessionId = previous is not null && !cliChanged ? previous.SessionId
                : options.Adapter.SessionIdFromCli ? "" : Guid.NewGuid().ToString(),
            SessionCreated = !cliChanged && (previous?.SessionCreated ?? false),
            PendingMessages = previous?.PendingMessages ?? [],
            // Kept until its cleanup is over: a runner killed meanwhile must leave the orphan's identity behind (PR #14).
            CliProcess = previous?.CliProcess,
            TurnInProgress = previous?.TurnInProgress ?? false,
            Usage = previous?.Usage,
            ContextTokens = cliChanged ? null : previous?.ContextTokens,
            ContextRetirePending = previous?.ContextRetirePending ?? false,
            LastTurn = previous?.LastTurn,
            TurnStarts = previous?.TurnStarts ?? [],
            GrantedPermissions = GrantedPermissions.From(agent),
        };
        files.WriteAgent(options.Agent);
        Save(state);
        Log("started");
        if (cliChanged)
        {
            Log("session_reset", new JsonObject { ["from"] = previous!.Cli, ["to"] = agent.Cli });
        }
        // A runner killed mid-turn left its CLI working on the session: stop it before anything else (PR #14).
        if (state.CliProcess is { } orphan)
        {
            await OrphanCli.StopAsync(options.Host, files, orphan, ct);
            Save(state with { CliProcess = null });
        }

        api = await ConnectAsync(ct);
        if (api is null)
        {
            return Stop();
        }
        Log("joined");
        if (state.Usage is { } pending)
        {
            if (pending is { Finish: null, Launched: true })
            {
                // The CLI ran: its work is settled as incomplete, whatever admission (holds, a new policy) would say now.
                Save(state with { Usage = pending with { Finish = new AttemptFinish(time.GetUtcNow(), "incomplete", state.SessionId) } });
            }
            else if (pending.Finish is null)
            {
                // Never launched (T-31 round 2): retired without charging, whatever the server saw (nothing, an open
                // reservation, or one it already retired behind a lost reply). The messages stay unacked; the next turn
                // admits a new id under the current policy.
                if (await WithServerAsync<object>(async c =>
                    {
                        await api!.CancelAttemptAsync(projectId, agent.Name, pending.Id, pending.Start, c);
                        return true;
                    }, ct) is null) return Stop();
                Save(state with { Usage = null });
            }
            if (!await FlushUsageAsync(ct)) return Stop();
        }
        // A rotation whose retirement a stop or an outage cut off (T-31 round 2, review 3).
        if (state.ContextRetirePending && !await RetireContextAsync(ct)) return Stop();

        if (agent.NewSession && !await RotateAsync(ct)) return Stop();
        if (state.TurnInProgress || state.PendingMessages.Count > 0)
        {
            // The previous runner crashed during a turn (FR-013), or left a delivered batch unfinished (retries used up,
            // stopped while paused or waiting for attach; PR #14 item 13): wait will not return those messages again,
            // so the unacknowledged ones go to recovery turns, a page at a time until none is left that no turn has
            // had (item 14: the inbox has no cursor; an agent that acks its page lets the next one through).
            var first = true;
            while (true)
            {
                var unacked = await WithServerAsync(c => api.InboxAsync(projectId, true, RecoveryPage, c, managed: true), ct);
                if (unacked is null)
                {
                    return Stop();
                }
                if (first && unacked.Count < RecoveryPage)
                {
                    // Pending ids acked meanwhile are done.
                    var open = unacked.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
                    Save(state with { PendingMessages = RemovePending(state.PendingMessages, id => !open.Contains(id)) });
                }
                first = false;
                var fresh = await WithoutPermitAnswersAsync([.. unacked.Where(m => !deliveredToTurn.Contains(m.Id))], ct);
                if (fresh.Count == 0)
                {
                    break;
                }
                Log("messages", Ids(fresh));
                // Read from the inbox = delivered: pending before the turn, as on the normal path (PR #14).
                Save(state with { PendingMessages = AddPending(state.PendingMessages, fresh) });
                var end = await TurnAsync(fresh, recovery: true, ct);
                if (end == TurnEnd.Failed)
                {
                    return RunnerExit.Failed;
                }
                if (end == TurnEnd.Stop)
                {
                    return Stop();
                }
            }
            Save(state with { TurnInProgress = false });
        }

        carried = [];
        while (!StopRequested())
        {
            List<MessageDto>? messages;
            if (carried.Count > 0)
            {
                // What did not fit the last prompt: already delivered and pending, so no wait.
                messages = carried;
            }
            else
            {
                if (agent.RotateAbove is long limit && state.ContextTokens > limit)
                {
                    if (!await RotateAsync(ct)) return Stop();
                    if (carried.Count > 0) continue; // already delivered during rotation, so wait would miss them
                }
                Save(state with { State = RunnerStatus.Waiting, Since = time.GetUtcNow() });
                Log("waiting");
                messages = await WaitForMessagesAsync(ct);
                if (messages is null)
                {
                    break;
                }
                messages = await WithoutPermitAnswersAsync(messages, ct);
                if (messages.Count == 0)
                {
                    continue;
                }
                Log("messages", Ids(messages));
                // Delivered: wait will not return them again, so they stay pending until their turn succeeds (PR #14).
                Save(state with { PendingMessages = AddPending(state.PendingMessages, messages) });
            }
            var end = await TurnAsync(messages, recovery: false, ct);
            if (end == TurnEnd.Failed)
            {
                return RunnerExit.Failed;
            }
            if (end == TurnEnd.Stop)
            {
                break;
            }
        }
        return Stop();
    }

    // ---- waiting ------------------------------------------------------------------------------------------------

    async Task<TeamApiClient?> ConnectAsync(CancellationToken ct) => await WithServerAsync(options.Connect, ct);

    /// <summary>Calls the server, backing off while it is unreachable; null when a stop is requested meanwhile.</summary>
    async Task<T?> WithServerAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct) where T : class
    {
        while (true)
        {
            if (StopRequested())
            {
                return null;
            }
            try
            {
                var result = await call(ct);
                ServerBack();
                reconnected = false;
                return result;
            }
            catch (CliException ex) when (ex.Code == ErrorCodes.ServerUnreachable)
            {
                if (!await ServerDownAsync(ex, ct))
                {
                    return null;
                }
            }
            catch (CliException ex)
            {
                await ReconnectOnceAsync(ex, ct);
            }
        }
    }

    /// <summary>
    /// A server error other than unreachable (unauthorized, agent_not_found…): join again once with a new token;
    /// the same kind of error right after the reconnect is rethrown and fails the runner (runner.md decisions).
    /// </summary>
    async Task ReconnectOnceAsync(CliException ex, CancellationToken ct)
    {
        if (reconnected)
        {
            throw ex;
        }
        reconnected = true;
        Log("reconnect", new JsonObject { ["error"] = AdapterText.OneLine(ex.Message) });
        var fresh = await options.Connect(ct);
        api?.Dispose();
        api = fresh;
    }

    /// <summary>Long-polls the inbox until messages arrive; null when a stop is requested (checked every Poll).</summary>
    async Task<List<MessageDto>?> WaitForMessagesAsync(CancellationToken ct)
    {
        var seconds = Math.Max(1, (int)timings.WaitPerCall.TotalSeconds);
        while (true)
        {
            if (StopRequested())
            {
                return null;
            }
            // An interrupt request with no turn running has nothing to interrupt.
            if (File.Exists(files.InterruptPath))
            {
                files.ClearInterrupt();
            }
            using var poll = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var watcher = WatchAsync(poll, () => Task.FromResult(StopRequested() ? CancelReason.StopNow : CancelReason.None), _ => { });
            try
            {
                var messages = await api!.WaitAsync(projectId, seconds, poll.Token, managed: true);
                ServerBack();
                reconnected = false;
                if (messages is { Count: > 0 })
                {
                    return messages;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return null;
            }
            catch (CliException ex) when (ex.Code == ErrorCodes.ServerUnreachable)
            {
                await poll.CancelAsync();
                await watcher;
                if (!await ServerDownAsync(ex, ct))
                {
                    return null;
                }
                continue;
            }
            catch (CliException ex)
            {
                await poll.CancelAsync();
                await watcher;
                await ReconnectOnceAsync(ex, ct);
                continue;
            }
            finally
            {
                await poll.CancelAsync();
            }
            await watcher;
        }
    }

    async Task<bool> ServerDownAsync(CliException ex, CancellationToken ct)
    {
        var delay = timings.ServerBackoff[Math.Min(serverFailures, timings.ServerBackoff.Count - 1)];
        serverFailures++;
        Save(state with { LastError = AdapterText.OneLine(ex.Message) });
        Log("server_unreachable", new JsonObject { ["error"] = AdapterText.OneLine(ex.Message) });
        Log("backoff", new JsonObject { ["delayMs"] = (long)delay.TotalMilliseconds, ["reason"] = "server_unreachable" });
        return await DelayAsync(delay, ct);
    }

    void ServerBack()
    {
        if (serverFailures > 0)
        {
            serverFailures = 0;
            Save(state with { LastError = null });
        }
    }

    // ---- turns --------------------------------------------------------------------------------------------------

    async Task<bool> RotateAsync(CancellationToken ct)
    {
        var (session, held, waited) = await AcquireSessionAsync([], ct);
        using (session)
        {
            if (session == null || StopRequested()) return false;
            // Without an attach, scanning the inbox would replay old unacked work after restart.
            // Attach may have read more messages without acknowledging them since the last poll.
            carried = waited ? await StillUnackedAsync(held, ct) : held;
            Save(state with
            {
                SessionId = options.Adapter.SessionIdFromCli ? "" : Guid.NewGuid().ToString(),
                SessionCreated = false,
                ContextTokens = null,
                ContextRetirePending = true,
            });
            Log("session_reset", new JsonObject { ["reason"] = agent.NewSession ? "manual" : "context" });
        }
        return await RetireContextAsync(ct);
    }

    /// <summary>
    /// T-31 review 6: the server's views must not keep showing the retired session's context. Outside the lock (an
    /// outage backs off without keeping an attach out); persisted until it succeeds, replayed on the next start.
    /// </summary>
    async Task<bool> RetireContextAsync(CancellationToken ct)
    {
        if (await WithServerAsync<object>(async c =>
            {
                await api!.RetireContextAsync(projectId, agent.Name, c);
                return true;
            }, ct) is null) return false;
        Save(state with { ContextRetirePending = false });
        return true;
    }

    /// <summary>
    /// The busy status reached the server but no CLI runs (stop, hold, outage before the spawn): clear it, bounded
    /// (T-31 rounds 4 and 6).
    /// </summary>
    async Task BoundedIdleAsync(CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(timings.WaitPerCall);
        try
        {
            await SetStatusAsync(AgentStatus.Idle, bounded.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// A stopping runner retires the attempt it admitted but never launched (T-31 round 3): one bounded try; offline,
    /// the unlaunched receipt stays in state.json and the next start cancels it.
    /// </summary>
    async Task CancelUnlaunchedAsync(CancellationToken ct)
    {
        if (state.Usage is not { Finish: null, Launched: false } unlaunched) return;
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(timings.WaitPerCall);
        try
        {
            await api!.CancelAttemptAsync(projectId, agent.Name, unlaunched.Id, unlaunched.Start, bounded.Token);
            Save(state with { Usage = null });
        }
        catch (Exception ex) when (ex is CliException or OperationCanceledException && !ct.IsCancellationRequested)
        {
        }
    }

    async Task<bool> FlushUsageAsync(CancellationToken ct)
    {
        if (state.Usage is not { Finish: { } finish } pending) return true;
        UsageSummary? result;
        if (StopRequested())
        {
            // T-31 review 4: a stopping runner still reports what its turn used (and a Claude limit, which pauses the
            // other runners): one bounded try; offline, the receipt stays in state.json for the next start.
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(timings.WaitPerCall);
            try
            {
                result = await api!.FinishAttemptAsync(projectId, agent.Name, pending.Id, finish, bounded.Token);
            }
            catch (Exception ex) when (ex is CliException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                return false;
            }
        }
        else
        {
            result = await WithServerAsync(c => api!.FinishAttemptAsync(projectId, agent.Name, pending.Id, finish, c), ct);
        }
        if (result == null) return false;
        // A finish makes its session the latest on the server: nothing older is left to retire.
        Save(state with { Usage = null, ContextTokens = finish.ContextTokens, ContextRetirePending = false });
        return true;
    }

    async Task<TurnEnd> TurnAsync(List<MessageDto> messages, bool recovery, CancellationToken ct)
    {
        carried = [];
        var sessionRetried = false;
        while (true)
        {
            if (await RespectRateLimitAsync(messages, ct) is not { } ready)
            {
                return TurnEnd.Stop;
            }
            messages = ready;
            if (!await YieldToAttachAsync(ct))
            {
                return TurnEnd.Stop;
            }
            FileLock? sessionLock;
            (sessionLock, messages, _) = await AcquireSessionAsync(messages, ct);
            if (sessionLock is null) return TurnEnd.Stop;
            TurnReport report;
            int exitCode;
            using (sessionLock)
            {
                // The batch may have been handled meanwhile (team attach held the session): only what is still
                // unacknowledged goes to the turn, and no turn when nothing is left (PR #14).
                messages = await StillUnackedAsync(messages, ct);
                if (messages.Count == 0)
                {
                    Log("batch_already_handled");
                    return TurnEnd.Done;
                }
                // One prompt is one CLI argument: bounded (PR #14 second review); the rest stays pending, unacked, for
                // the turn that follows at once.
                (messages, carried) = Prompts.Fit(messages, m => PromptFor(m, recovery), Prompts.MaxPromptBytes);
                if (carried.Count > 0)
                {
                    Log("batch_deferred", Ids(carried));
                }
                if (StopRequested()) return TurnEnd.Stop;
                // T-31 round 6: busy first, so admission is the LAST server call before the spawn (a hold confirmed
                // while the status PUT was slow is seen). Every path that does not spawn sets Idle again.
                await SetStatusAsync(AgentStatus.Busy, ct);
                if (StopRequested())
                {
                    await BoundedIdleAsync(ct);
                    return TurnEnd.Stop;
                }
                var start = new AttemptStart(agent.Cli, state.SessionId, !state.SessionCreated, agent.PolicyRevision);
                Admission admission;
                PendingUsage pending;
                try
                {
                    // An attempt whose admission an outage cut off was never launched: retired without charging (the
                    // server may hold it, or not), then this turn asks with a new id.
                    if (state.Usage is { Finish: null, Launched: false } unlaunched)
                    {
                        await api!.CancelAttemptAsync(projectId, agent.Name, unlaunched.Id, unlaunched.Start, ct);
                        Save(state with { Usage = null });
                    }
                    pending = new PendingUsage(Ulid.NewUlid().ToString(), start);
                    Save(state with { Usage = pending });
                    admission = await api!.StartAttemptAsync(projectId, agent.Name, pending.Id, pending.Start, ct);
                    ServerBack();
                    reconnected = false;
                }
                catch (CliException ex)
                {
                    // T-31 review 5: no backoff under session.lock; the next pass takes it again and rechecks the batch.
                    sessionLock.Dispose();
                    messages = [.. messages, .. carried];
                    carried = [];
                    await BoundedIdleAsync(ct);
                    if (ex.Code == ErrorCodes.ServerUnreachable)
                    {
                        if (!await ServerDownAsync(ex, ct)) return TurnEnd.Stop;
                    }
                    else
                    {
                        await ReconnectOnceAsync(ex, ct);
                    }
                    if (StopRequested()) return TurnEnd.Stop;
                    continue;
                }
                if (!admission.Admitted)
                {
                    sessionLock.Dispose();
                    var reason = string.Join(", ", admission.Holds.Select(h => h.Reason));
                    Save(state with { Usage = null, State = RunnerStatus.Paused, LastError = reason, Since = time.GetUtcNow() });
                    messages = [.. messages, .. carried];
                    carried = [];
                    await BoundedIdleAsync(ct);
                    var until = admission.Holds.Min(h => h.RetryAt) ?? time.GetUtcNow().AddSeconds(30);
                    var delay = Math.Clamp((until - time.GetUtcNow()).TotalSeconds, 1, 30);
                    if (!await DelayAsync(TimeSpan.FromSeconds(delay), ct)) return TurnEnd.Stop;
                    continue;
                }
                sessionRetry = SessionRetry.None;
                // T-31 round 3: a stop asked while admission was answering launches nothing (no server call is left
                // before the spawn); Launched is set only once the CLI process exists (RunOneTurnAsync).
                if (StopRequested())
                {
                    await CancelUnlaunchedAsync(ct);
                    await BoundedIdleAsync(ct);
                    return TurnEnd.Stop;
                }
                (report, exitCode) = await RunOneTurnAsync(messages, recovery, ct, allowSessionRetry: !sessionRetried);
            }

            if (!await FlushUsageAsync(ct)) return TurnEnd.Stop;
            if (report.LimitReset != null)
            {
                Save(state with { TurnInProgress = false });
                messages = [.. messages, .. carried];
                carried = [];
                continue;
            }
            if (sessionRetry == SessionRetry.Retry)
            {
                // The lock is free again: the retry is a turn like any other and re-enters through the rate limit, the
                // attach check and the unacknowledged check at the top (one retry per batch; no failure is counted).
                sessionRetry = SessionRetry.None;
                sessionRetried = true;
                Save(state with { TurnInProgress = false });
                // The whole batch goes back, not only the fitted prefix: what was deferred is still ours to deliver (the next
                // pass re-checks it under the lock and fits it again; if that inbox read fails it must not be lost).
                messages = [.. messages, .. carried];
                carried = [];
                if (StopRequested())
                {
                    return TurnEnd.Stop;
                }
                continue;
            }

            switch (report.Outcome)
            {
                case TurnOutcome.Ok or TurnOutcome.Interrupted:
                    var done = report.Outcome == TurnOutcome.Ok ? messages.Select(m => m.Id).ToHashSet(StringComparer.Ordinal) : [];
                    Save(state with
                    {
                        TurnInProgress = false,
                        ConsecutiveFailures = 0,
                        LastError = null,
                        PendingMessages = RemovePending(state.PendingMessages, done.Contains),
                    });
                    return TurnEnd.Done;
                case TurnOutcome.AuthFailed:
                    Save(state with { TurnInProgress = false, ConsecutiveFailures = state.ConsecutiveFailures + 1, LastError = report.Error });
                    await FailAsync(ct);
                    return TurnEnd.Failed;
                default:
                    var failures = state.ConsecutiveFailures + 1;
                    Save(state with { TurnInProgress = false, ConsecutiveFailures = failures, LastError = report.Error ?? $"exit {exitCode}" });
                    if (failures >= timings.MaxConsecutiveFailures)
                    {
                        await FailAsync(ct);
                        return TurnEnd.Failed;
                    }
                    var delay = timings.TurnBackoff[Math.Min(failures - 1, timings.TurnBackoff.Count - 1)];
                    Save(state with { State = RunnerStatus.Waiting, Since = time.GetUtcNow() });
                    Log("backoff", new JsonObject { ["delayMs"] = (long)delay.TotalMilliseconds, ["failures"] = failures });
                    if (!await DelayAsync(delay, ct))
                    {
                        return TurnEnd.Stop;
                    }
                    // A failed turn is retried with the same messages (wait will not return them again) plus those that
                    // arrived meanwhile; Prompts puts directives first.
                    messages = await WithPendingAsync(messages, ct);
                    break;
            }
        }
    }

    /// <summary>
    /// <paramref name="messages"/> without those acknowledged since delivery (dropped from pendingMessages too), plus
    /// unacknowledged ones no turn has had: an attached session that read its inbox made them delivered, so wait will
    /// not return them. A full inbox page cannot prove that missing IDs were acknowledged.
    /// </summary>
    async Task<List<MessageDto>> StillUnackedAsync(List<MessageDto> messages, CancellationToken ct)
    {
        List<MessageDto> unacked;
        try
        {
            unacked = await api!.InboxAsync(projectId, true, RecoveryPage, ct, managed: true);
        }
        catch (CliException)
        {
            return messages;
        }
        // A full page can hide older pending IDs. Keep them, but never drop newly delivered IDs.
        var open = unacked.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        if (unacked.Count >= RecoveryPage) open.UnionWith(messages.Select(m => m.Id));
        var inBatch = messages.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var acked = inBatch.Where(id => !open.Contains(id)).ToHashSet(StringComparer.Ordinal);
        var added = await WithoutPermitAnswersAsync([.. unacked.Where(m => !inBatch.Contains(m.Id) && !deliveredToTurn.Contains(m.Id))], ct);
        if (acked.Count == 0 && added.Count == 0)
        {
            return messages;
        }
        if (added.Count > 0)
        {
            Log("messages", Ids(added));
        }
        Save(state with
        {
            PendingMessages = AddPending(RemovePending(state.PendingMessages, acked.Contains), added),
        });
        return [.. messages.Where(m => open.Contains(m.Id)), .. added];
    }

    async Task<List<MessageDto>> WithPendingAsync(List<MessageDto> messages, CancellationToken ct)
    {
        try
        {
            var unacked = await api!.InboxAsync(projectId, true, 100, ct, managed: true);
            var added = await WithoutPermitAnswersAsync([.. unacked.Where(m => !deliveredToTurn.Contains(m.Id))], ct);
            if (added.Count > 0)
            {
                Log("messages", Ids(added));
                Save(state with { PendingMessages = AddPending(state.PendingMessages, added) });
            }
            return [.. messages, .. added];
        }
        catch (CliException)
        {
            // Server hiccup: retry with what we have; the rest arrives with the next wait.
            return messages;
        }
    }

    /// <summary>
    /// Architect (T-8 QA): human's answer (from human only) to a permit question (thread perm-&lt;agent&gt;, replyTo = a question of this
    /// agent there) has already been consumed by permit: the runner acks it and logs `permission_answer`, no turn.
    /// The other messages of the batch go on as usual. If the ack fails the answer stays out of the turn anyway.
    /// </summary>
    async Task<List<MessageDto>> WithoutPermitAnswersAsync(List<MessageDto> messages, CancellationToken ct)
    {
        var thread = $"perm-{agent.Name}";
        var answers = new List<MessageDto>();
        foreach (var m in messages)
        {
            // Only human answers permit: another agent's answer there is a normal message for the agent.
            if (m.Type == MessageType.Answer && m.Thread == thread && Address.TryParse(m.From, out var from) && from.Kind == AddressKind.Human
                && m.ReplyTo is { } replyTo && await IsOurQuestionAsync(replyTo, ct))
            {
                answers.Add(m);
            }
        }
        if (answers.Count == 0)
        {
            return messages;
        }
        var ids = answers.Select(m => m.Id).ToList();
        deliveredToTurn.UnionWith(ids);
        try
        {
            await api!.AckAsync(projectId, ids, ct);
        }
        catch (CliException)
        {
        }
        Log("permission_answer", Ids(answers));
        return [.. messages.Where(m => !ids.Contains(m.Id))];
    }

    string PromptFor(IReadOnlyList<MessageDto> messages, bool recovery)
    {
        var create = !state.SessionCreated || introduceNext;
        return recovery ? Prompts.Recovery(agent, messages, create)
            : create ? Prompts.First(agent, messages) : Prompts.Later(agent, messages);
    }

    /// <param name="allowSessionRetry">
    /// T-21: false on the one retry after the CLI said our session already exists / does not exist; no further retry.
    /// </param>
    /// <summary>Runs the admitted turn: the caller already reported busy and was admitted, with no server call left.</summary>
    async Task<(TurnReport Report, int ExitCode)> RunOneTurnAsync(List<MessageDto> messages, bool recovery, CancellationToken ct,
        bool allowSessionRetry = true)
    {
        var started = time.GetUtcNow();
        Save(state with
        {
            State = RunnerStatus.Running,
            Since = started,
            TurnInProgress = true,
        });
        // The rate limit and the last turn count CLI processes that exist (T-31 rounds 4-5): ONE save when the process
        // exists, timed then, so no state.json has the process without its launched attempt (a crash there must not
        // make recovery kill a real CLI and cancel its real attempt).
        void Spawned(CliProcess? process)
        {
            started = time.GetUtcNow();
            var starts = RecentStarts();
            Save(state with
            {
                CliProcess = process ?? state.CliProcess,
                Usage = state.Usage! with { Launched = true },
                TurnStarts = [.. starts, started],
                LastTurn = new LastTurn { StartedAt = started },
            });
        }
        var turn = ++turnNumber;
        deliveredToTurn.UnionWith(messages.Select(m => m.Id));

        var create = !state.SessionCreated;
        var prompt = PromptFor(messages, recovery);
        introduceNext = false;
        var request = new TurnRequest
        {
            Agent = agent,
            SessionId = state.SessionId,
            CreateSession = create,
            Prompt = prompt,
            TeamExecutable = options.TeamExecutable,
            CliExecutable = options.CliExecutable,
        };
        var invocation = RunnerEnvironment.Apply(options.Adapter.BuildTurn(request), files, options.Agent);
        Log("turn_start", new JsonObject
        {
            ["turn"] = turn,
            ["messages"] = new JsonArray(messages.Select(m => (JsonNode)m.Id).ToArray()),
            ["args"] = new JsonArray(invocation.Arguments.Select(a => (JsonNode)a).ToArray()),
        });

        var stdout = new List<string>();
        var stderr = new List<string>();
        var reason = CancelReason.None;
        // The turn clock counts working time only: it is paused while a permission question waits for human (T082).
        var limit = timings.TurnTimeoutUnit * agent.TurnTimeoutMinutes;
        var worked = TimeSpan.Zero;
        // Architect (T-10): one question after another must not pause a turn for ever.
        var maxPaused = timings.PermissionTimeoutUnit * (2 * agent.LongestPermissionMinutes);
        var paused = TimeSpan.Zero;
        var last = time.GetTimestamp();
        async Task<CancelReason> CheckAsync()
        {
            var now = time.GetTimestamp();
            var elapsed = time.GetElapsedTime(last, now);
            if (paused < maxPaused && await WaitingForHumanAsync(now, ct))
            {
                paused += elapsed;
            }
            else
            {
                worked += elapsed;
            }
            last = now;
            return worked >= limit ? CancelReason.Timeout : TurnCancelReason();
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watcher = WatchAsync(cancel, CheckAsync, r => reason = r);
        var heartbeat = HeartbeatAsync(cancel.Token);
        var clock = Stopwatch.StartNew();
        TurnReport report;
        int exitCode;
        string? reportedSession = null;
        CliProcess? turnProcess = null;
        var endedByItself = false;
        try
        {
            Action<string> onStdout = line =>
            {
                lock (stdout) { stdout.Add(line); }
                files.LogCli(turn, line, stderr: false);
                if (options.Adapter.SessionIdFromCli && options.Adapter.SessionIdFrom(line) is { } cliSession)
                {
                    AdoptCliSession(cliSession, turn);
                }
            };
            Action<string> onStderr = line => { lock (stderr) { stderr.Add(line); } files.LogCli(turn, line, stderr: true); };
            ProcessResult result;
            if (options.Host is IProcessGroupHost groups)
            {
                // Launched only once the CLI process exists: before that, the attempt is cancelled, not settled.
                result = await groups.RunAsync(invocation,
                    process => Spawned(turnProcess = process),
                    onStdout, onStderr, cancel.Token);
            }
            else
            {
                // A host that does not report the start: launched from here on.
                Spawned(null);
                result = await options.Host.RunAsync(invocation, onStdout, onStderr, cancel.Token);
            }
            exitCode = result.ExitCode;
            endedByItself = !result.Canceled;
            // T-21: whatever the outcome (canceled, failed, timeout), output that already named our session (claude
            // system/init, copilot session.start) means the CLI created it: the next turn resumes it instead of creating it again.
            var summary = options.Adapter.Summarize(Snapshot(stdout), Snapshot(stderr), result.ExitCode);
            reportedSession = summary.SessionId;
            report = result.Canceled ? Canceled(reason) : summary;
            if (!options.Adapter.SessionIdFromCli && report.Outcome == TurnOutcome.Ok && report.SessionId is { } reported
                && !string.Equals(reported, state.SessionId, StringComparison.OrdinalIgnoreCase))
            {
                // The CLI worked on another session: never store it as ours (runner.md decisions).
                report = report with
                {
                    Outcome = TurnOutcome.Failed,
                    Error = $"CLI reported session {AdapterText.OneLine(reported)}, expected {state.SessionId}",
                };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            exitCode = -1;
            report = new TurnReport { Outcome = TurnOutcome.Failed, Error = $"cannot run {options.CliExecutable}: {AdapterText.OneLine(ex.Message)}" };
        }
        finally
        {
            await cancel.CancelAsync();
        }
        var completedAt = time.GetUtcNow();
        // A CLI that never started (cannot run, shutdown before the spawn) did no work: its receipt stays unlaunched and
        // is cancelled before the next admission or on restart, never settled.
        if (state.Usage is { Launched: true } launched)
        {
            Save(state with { Usage = launched with { Finish = new AttemptFinish(completedAt,
                report.Outcome == TurnOutcome.Ok ? "completed" : "failed", reportedSession ?? state.SessionId,
                report.Tokens, report.ContextTokens, agent.Cli == "claude" ? report.CostUsd : null,
                report.LimitReset != null, report.LimitReset is string reset ? ClaudeAdapter.ResetAt(reset, completedAt) : null) } });
        }
        await watcher;
        await heartbeat;
        ct.ThrowIfCancellationRequested();
        // T-14 (review 11): a canceled turn's group is already killed; one that ended by itself may have left children.
        if (endedByItself && turnProcess is { } ended && options.Host is IProcessGroupHost endedHost
            && await endedHost.EndGroupAsync(ended, CancellationToken.None) is > 0 and var count)
        {
            Log("turn_children_killed", new JsonObject { ["turn"] = turn, ["count"] = count });
        }
        await ExpirePendingQuestionAsync(ct);
        if (reason == CancelReason.Interrupt)
        {
            attachInterruptedAt = time.GetTimestamp();
        }

        Log("turn_end", new JsonObject
        {
            ["turn"] = turn,
            ["exitCode"] = exitCode,
            ["outcome"] = Snake(report.Outcome),
            ["durationMs"] = clock.ElapsedMilliseconds,
            ["costUsd"] = report.CostUsd is { } cost ? JsonValue.Create(cost) : null,
        });
        await SetStatusAsync(AgentStatus.Idle, ct);
        Save(state with
        {
            CliProcess = null,
            // (A CLI that chooses its own id and never reported a valid one has no session to resume: not created.)
            SessionCreated = state.SessionCreated || (exitCode == 0 && report.Outcome == TurnOutcome.Ok && state.SessionId.Length > 0)
                || string.Equals(reportedSession, state.SessionId, StringComparison.OrdinalIgnoreCase),
            LastTurn = new LastTurn
            {
                StartedAt = started,
                EndedAt = time.GetUtcNow(),
                ExitCode = exitCode,
                Outcome = report.Outcome,
                CostUsd = report.CostUsd,
            },
        });
        // T-21: sessionCreated disagrees with the CLI (a create turn interrupted after the CLI made the session, or
        // marked created by a canceled turn before the CLI saved it): fix it and retry once at once, no failure counted.
        // Only a retry DECISION is made here (round 2): the session lock is released first and the caller goes back through
        // the rate, attach and unacknowledged gates, so a paused runner holds no lock and a message acknowledged meanwhile
        // is not delivered again. The CLI's own startup line is looked for on stderr only, anchored: the same words quoted
        // inside a failed result (stdout) are just a failed turn.
        if (allowSessionRetry && report.Outcome == TurnOutcome.Failed)
        {
            var errors = Snapshot(stderr);
            // (A CLI that chooses its own id has none before its first turn: nothing to be "in use".)
            if (create && state.SessionId.Length > 0 && AdapterText.IsSessionInUse(errors, state.SessionId))
            {
                Log("session_in_use", new JsonObject { ["turn"] = turn, ["sessionId"] = state.SessionId });
                Save(state with { SessionCreated = true });
                introduceNext = true; // the same prompt with the introduction: the existing session may never have had it
                sessionRetry = SessionRetry.Retry;
            }
            else if (!create && AdapterText.IsSessionMissing(errors, state.SessionId))
            {
                Log("session_missing", new JsonObject { ["turn"] = turn, ["sessionId"] = state.SessionId });
                Save(state with { SessionCreated = false });
                sessionRetry = SessionRetry.Retry;
            }
        }
        return (report, exitCode);
    }

    enum SessionRetry
    {
        None,
        Retry,
    }

    /// <summary>Set by <see cref="RunOneTurnAsync"/>: the CLI's session state disagreed with ours, run the batch once more.</summary>
    SessionRetry sessionRetry;

    /// <summary>The next prompt is the one with the introduction although the session exists (after "already in use").</summary>
    bool introduceNext;

    static List<string> Snapshot(List<string> lines)
    {
        lock (lines)
        {
            return [.. lines];
        }
    }

    /// <summary>
    /// 008 R1: the session id a CLI that chooses it reported while streaming. Stored at once (state.json), so a turn
    /// stopped afterwards still resumes it; another id than the stored one replaces it and is logged.
    /// </summary>
    void AdoptCliSession(string sessionId, int turn)
    {
        lock (sessionGate)
        {
            if (state.SessionCreated && string.Equals(state.SessionId, sessionId, StringComparison.Ordinal))
            {
                return;
            }
            var before = state.SessionCreated ? state.SessionId : "";
            Save(state with { SessionId = sessionId, SessionCreated = true });
            if (before.Length > 0)
            {
                Log("session_changed", new JsonObject { ["turn"] = turn, ["from"] = before, ["to"] = sessionId });
            }
        }
    }

    readonly object sessionGate = new();

    /// <summary>
    /// permit is killed with the CLI: a question still pending when the turn ends would stay open in human's inbox
    /// forever. Closed with a status in its thread (contracts/permit.md), then permission.json is removed.
    /// </summary>
    async Task ExpirePendingQuestionAsync(CancellationToken ct)
    {
        if (!File.Exists(files.PermissionPath))
        {
            return;
        }
        var pending = files.TryReadPermission();
        if (File.Exists(files.PermissionPath))
        {
            files.ClearPermission();
        }
        if (pending is null)
        {
            return;
        }
        // pr-t14 review 2: every question timed out without its notice, then the one still pending.
        // 010: the server closes the question of a delegated request itself, once the request is cancelled.
        if (pending.PermissionId is { } permissionId && await IsOurPermissionAsync(permissionId, ct))
        {
            Log("permission_cancelled", new JsonObject { ["permissionId"] = permissionId });
            try
            {
                await api!.CancelPermissionAsync(projectId, permissionId, ct);
            }
            catch (CliException)
            {
                // Nobody polls it any more: the server denies it after 30 s.
            }
        }
        var ids = (pending.Expired ?? []).Append(pending.PermissionId is null ? pending.QuestionId : null).OfType<string>().Distinct(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            // permission.json is writable by the agent: only a real question of this agent is announced as expired.
            if (!await IsOurQuestionAsync(id, ct))
            {
                continue;
            }
            Log("permission_expired", new JsonObject { ["questionId"] = id });
            await Permit.PermitDecision.ExpiredAsync(api!, projectId, agent.Name, id, ct);
        }
    }

    /// <summary>Questions seen in permission.json during this runner: when first seen, and whether permit really asked it.</summary>
    readonly Dictionary<string, (long FirstSeen, bool Real)> questions = new(StringComparer.Ordinal);

    /// <summary>
    /// True while the turn waits for human on a real permission question: permission.json names a question this agent
    /// sent to human in perm-&lt;agent&gt; (the file is writable by the agent, T-10), for at most permissionTimeoutMinutes
    /// + 1 from when the runner first saw it (permit gives up by then; a file it left behind must not stop the clock).
    /// 010: or on a delegated request of this agent, whoever it waits for, for at most all its phases + 1.
    /// </summary>
    async Task<bool> WaitingForHumanAsync(long now, CancellationToken ct)
    {
        var pending = files.TryReadPermission();
        if ((pending?.PermissionId ?? pending?.QuestionId) is not { } id)
        {
            // No file, an unreadable one, or only expired questions (T-14: permit already denied): the clock runs.
            return false;
        }
        if (!questions.TryGetValue(id, out var seen))
        {
            seen = (now, pending!.PermissionId is null ? await IsOurQuestionAsync(id, ct) : await IsOurPermissionAsync(id, ct));
            questions[id] = seen;
        }
        return seen.Real && time.GetElapsedTime(seen.FirstSeen, now) < timings.PermissionTimeoutUnit * (agent.LongestPermissionMinutes + 1);
    }

    /// <summary>
    /// A permission request of this agent (checked once per id: reading it counts as a poll, and must not keep alive a
    /// request that permit no longer waits for); false when the server cannot tell.
    /// </summary>
    async Task<bool> IsOurPermissionAsync(string id, CancellationToken ct)
    {
        if (questions.TryGetValue(id, out var seen))
        {
            return seen.Real;
        }
        try
        {
            var p = await api!.PermissionAsync(projectId, id, ct);
            return Address.TryParse(p.Agent, out var from) && string.Equals(from.Name, agent.Name, StringComparison.Ordinal);
        }
        catch (CliException)
        {
            return false;
        }
    }

    /// <summary>A question in perm-&lt;agent&gt; sent by this agent (checked once per id); false when the server cannot tell.</summary>
    async Task<bool> IsOurQuestionAsync(string questionId, CancellationToken ct)
    {
        if (questions.TryGetValue(questionId, out var seen))
        {
            return seen.Real;
        }
        try
        {
            // T-14 (review 9): that one message, not perm-<agent>, which grows with every permission ever asked.
            var m = await api!.GetMessageAsync(projectId, questionId, ct);
            return m.Thread == $"perm-{agent.Name}" && m.Type == MessageType.Question
                && Address.TryParse(m.From, out var from) && from.Kind == AddressKind.Agent
                && string.Equals(from.Name, agent.Name, StringComparison.Ordinal);
        }
        catch (CliException)
        {
            return false;
        }
    }

    TurnReport Canceled(CancelReason reason) => reason switch
    {
        CancelReason.Interrupt => new TurnReport { Outcome = TurnOutcome.Interrupted, Error = "interrupted by team attach --now" },
        CancelReason.StopNow => new TurnReport { Outcome = TurnOutcome.Interrupted, Error = "interrupted by team stop --now" },
        CancelReason.Timeout => new TurnReport
        {
            Outcome = TurnOutcome.Timeout,
            Error = $"turn timed out after {agent.TurnTimeoutMinutes.ToString(CultureInfo.InvariantCulture)} minutes",
        },
        _ => new TurnReport { Outcome = TurnOutcome.Interrupted, Error = "interrupted" },
    };

    /// <summary>During a turn: an interrupt request (deleted once seen) or a stop request with --now cancels it.</summary>
    CancelReason TurnCancelReason()
    {
        if (File.Exists(files.InterruptPath))
        {
            files.ClearInterrupt();
            return CancelReason.Interrupt;
        }
        return StopRequested() && ReadStopSafe()?.Now == true ? CancelReason.StopNow : CancelReason.None;
    }

    /// <summary>
    /// After `attach --now` interrupted a turn, attach polls for the session lock: queued messages must not let the
    /// runner take it back first. Waits until someone else holds it, at most AttachYield; false on a stop request.
    /// </summary>
    async Task<bool> YieldToAttachAsync(CancellationToken ct)
    {
        if (attachInterruptedAt is not { } since)
        {
            return true;
        }
        attachInterruptedAt = null;
        if (files.IsSessionLocked() || time.GetElapsedTime(since) >= timings.AttachYield)
        {
            return true;
        }
        Log("attach_yield");
        return await PollUntilAsync(files.IsSessionLocked, timings.AttachYield, since, ct);
    }

    // Inbox reads mark messages delivered. Keep the refreshed batch and persist its IDs for crash recovery.
    async Task<(FileLock? Session, List<MessageDto> Batch, bool Waited)> AcquireSessionAsync(List<MessageDto> batch, CancellationToken ct, bool rateLimited = false)
    {
        var session = files.TryLockSession();
        if (session is not null) return (session, batch, false);
        Log("attach_wait");
        if (!rateLimited && state.State != RunnerStatus.Starting)
            Save(state with { State = RunnerStatus.Waiting, Since = time.GetUtcNow() });
        var since = time.GetTimestamp();
        var notified = false;
        var directiveNotified = false;
        bool TryAcquire() => (session = files.TryLockSession()) is not null;
        while (!StopRequested())
        {
            var directive = batch.Any(m => m.Type == MessageType.Directive);
            if (batch.Count > 0 && !directiveNotified && (directive || !notified && time.GetElapsedTime(since) >= timings.AttachNotice))
            {
                if (TryAcquire()) break;
                var count = batch.Count.ToString(CultureInfo.InvariantCulture);
                var held = batch.Count == 1 ? "message" : "messages";
                var detail = directive ? ", including a directive" : "";
                await ObserveAttachAsync(async token =>
                {
                    if (await TellHumanAsync(MessageType.Info,
                        $"{agent.Name} is attached with {count} {held} waiting{detail}. Exit the attached CLI to let the runner resume.", token))
                    {
                        notified = true;
                        directiveNotified = directive;
                    }
                }, ct);
            }
            if (!await PollUntilAsync(TryAcquire, timings.AttachRefresh, time.GetTimestamp(), ct) || session is not null) break;
            var wasEmpty = batch.Count == 0;
            await ObserveAttachAsync(async token => { batch = await StillUnackedAsync(batch, token); }, ct);
            if (wasEmpty) since = time.GetTimestamp();
        }
        return (session, batch, true);
    }

    // A slow server must not leave the runner stuck on a notice after detach or a stop request.
    async Task ObserveAttachAsync(Func<CancellationToken, Task> observe, CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await observe(bounded.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Log("attach_observation_timeout");
        }
    }

    // ---- limits, failure, stop ----------------------------------------------------------------------------------

    IReadOnlyList<DateTimeOffset> RecentStarts()
    {
        var since = time.GetUtcNow() - timings.RateWindow;
        return state.TurnStarts.Where(s => s > since).ToList();
    }

    /// <summary>At most maxTurnsPerHour turns in any window (FR-011): pause, tell human once, resume when allowed.</summary>
    async Task<List<MessageDto>?> RespectRateLimitAsync(List<MessageDto> batch, CancellationToken ct)
    {
        var recent = RecentStarts();
        if (recent.Count < agent.MaxTurnsPerHour)
        {
            return batch;
        }
        var until = recent.Min() + timings.RateWindow;
        Save(state with { State = RunnerStatus.Paused, Since = time.GetUtcNow(), TurnStarts = recent });
        Log("paused", new JsonObject { ["until"] = until.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) });
        await TellHumanAsync(MessageType.Info,
            $"Runner of {agent.Name} paused: {agent.MaxTurnsPerHour.ToString(CultureInfo.InvariantCulture)} turns in the last " +
            $"{timings.RateWindow.TotalMinutes.ToString(CultureInfo.InvariantCulture)} minutes (maxTurnsPerHour). " +
            $"It resumes by itself at {until.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} UTC.", ct);
        while (RecentStarts() is { } starts && starts.Count >= agent.MaxTurnsPerHour)
        {
            var wait = starts.Min() + timings.RateWindow - time.GetUtcNow();
            if (!await PollUntilAsync(files.IsSessionLocked, wait, time.GetTimestamp(), ct)) return null;
            if (!files.IsSessionLocked()) continue;

            // Observe the whole attach, even if the limit expires meanwhile. Release the lock
            // immediately on detach so another attach can start during the remaining pause.
            var (session, refreshed, _) = await AcquireSessionAsync(batch, ct, rateLimited: true);
            if (session is null) return null;
            session.Dispose();
            batch = refreshed;
        }
        Log("resumed");
        return batch;
    }

    async Task FailAsync(CancellationToken ct)
    {
        Save(state with { State = RunnerStatus.Failed, Since = time.GetUtcNow() });
        Log("failed", new JsonObject { ["error"] = state.LastError });
        await TellHumanAsync(MessageType.Bug,
            $"Runner of {agent.Name} stopped (failed) after {state.ConsecutiveFailures.ToString(CultureInfo.InvariantCulture)} " +
            $"failed turn(s). Last error: {state.LastError}. Check `team logs {agent.Name}`, then `team restart {agent.Name}`.", ct);
    }

    RunnerExit Stop()
    {
        Log("stopping");
        Save(state with { State = RunnerStatus.Stopped, Since = time.GetUtcNow(), TurnInProgress = false });
        if (File.Exists(files.StopPath))
        {
            files.ClearStop();
        }
        Log("stopped");
        return RunnerExit.Stopped;
    }

    /// <summary>Every stop file is honoured, whatever its time (up/restart delete leftovers before starting).</summary>
    bool StopRequested() => File.Exists(files.StopPath);

    StopRequest? ReadStopSafe()
    {
        try
        {
            return files.ReadStop();
        }
        catch (RunnerException)
        {
            // Unreadable: still a request to stop (never stop the wrong way round), and never "now".
            return new StopRequest(false, time.GetUtcNow());
        }
    }

    /// <summary>Waits <paramref name="delay"/>; false as soon as a stop is requested.</summary>
    Task<bool> DelayAsync(TimeSpan delay, CancellationToken ct) => PollUntilAsync(() => false, delay, time.GetTimestamp(), ct);

    /// <summary>See <see cref="RunnerPoll.UntilAsync"/>: done, then a stop request, then the limit.</summary>
    Task<bool> PollUntilAsync(Func<bool> done, TimeSpan? limit, long since, CancellationToken ct) =>
        RunnerPoll.UntilAsync(done, StopRequested, limit, since, timings.Poll, time, ct);

    /// <summary>Checks <paramref name="check"/> every Poll until <paramref name="target"/> is canceled; cancels it on a reason.</summary>
    async Task WatchAsync(CancellationTokenSource target, Func<Task<CancelReason>> check, Action<CancelReason> onReason)
    {
        try
        {
            while (!target.IsCancellationRequested)
            {
                await Task.Delay(timings.Poll, time, target.Token);
                if (await check() is var reason and not CancelReason.None)
                {
                    onReason(reason);
                    await target.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// 010 research R5: signs of life until the turn ends, apart from the turn clock so that a slow server delays neither.
    /// It only reads: re-sending "busy" could overwrite the "idle" that follows the turn.
    /// </summary>
    async Task HeartbeatAsync(CancellationToken turn)
    {
        while (!turn.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(timings.Heartbeat, time, turn);
                await api!.MeAsync(projectId, turn);
            }
            catch (Exception) when (turn.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // The next one tries again; meanwhile the server only routes permission requests to the human.
            }
        }
    }

    // ---- server, state, log -------------------------------------------------------------------------------------

    async Task SetStatusAsync(AgentStatus status, CancellationToken ct)
    {
        try
        {
            await api!.SetStatusAsync(projectId, status, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Status is informative: a server hiccup must not fail the turn.
        }
    }

    async Task<bool> TellHumanAsync(MessageType type, string body, CancellationToken ct)
    {
        try
        {
            await api!.SendAsync(projectId, new SendMessageRequest
            {
                To = [Identity.Human],
                Type = type,
                Thread = $"runner-{agent.Name}",
                Body = body,
            }, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best effort: the runner may be failing precisely because the server refuses it.
            Log("tell_human_failed", new JsonObject { ["error"] = AdapterText.OneLine(ex.Message) });
            return false;
        }
    }

    void Save(RunnerState next)
    {
        state = next;
        files.WriteState(next);
    }

    void Log(string name, JsonObject? fields = null) => files.LogEvent(name, fields);

    static JsonObject Ids(IEnumerable<MessageDto> messages) =>
        new() { ["ids"] = new JsonArray(messages.Select(m => (JsonNode)m.Id).ToArray()) };

    /// <summary>The pending ids plus those of <paramref name="messages"/>: order kept, no duplicates (PR #14).</summary>
    static IReadOnlyList<string> AddPending(IEnumerable<string> pending, IEnumerable<MessageDto> messages) =>
        [.. pending.Union(messages.Select(m => m.Id), StringComparer.Ordinal)];

    /// <summary>The pending ids without those <paramref name="remove"/> picks (done, acked).</summary>
    static IReadOnlyList<string> RemovePending(IEnumerable<string> pending, Func<string, bool> remove) =>
        [.. pending.Where(id => !remove(id))];

    static string Snake(TurnOutcome outcome) => outcome switch
    {
        TurnOutcome.AuthFailed => "auth_failed",
        _ => outcome.ToString().ToLowerInvariant(),
    };
}
