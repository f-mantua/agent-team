using System.Globalization;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Cli.Runner;

public sealed partial class RunnerLoop
{
    // One observer for both reasons a session can remain unavailable, sharing the runner's persisted batch.
    sealed class SessionWait(RunnerLoop loop)
    {
        // Inbox reads mark messages delivered. Keep the refreshed batch and persist its IDs for crash recovery.
        public async Task<(FileLock? Session, List<MessageDto> Batch, bool Waited)> AcquireSessionAsync(List<MessageDto> batch, CancellationToken ct, bool rateLimited = false)
        {
            var session = loop.files.TryLockSession();
            if (session is not null) return (session, batch, false);
            loop.Log("attach_wait");
            if (!rateLimited && loop.state.State != RunnerStatus.Starting)
                loop.Save(loop.state with { State = RunnerStatus.Waiting, Since = loop.time.GetUtcNow() });
            var since = loop.time.GetTimestamp();
            var notified = false;
            var directiveNotified = false;
            bool TryAcquire() => (session = loop.files.TryLockSession()) is not null;
            while (!loop.StopRequested())
            {
                var directive = batch.Any(m => m.Type == MessageType.Directive);
                if (batch.Count > 0 && !directiveNotified && (directive || !notified && loop.time.GetElapsedTime(since) >= loop.timings.AttachNotice))
                {
                    if (TryAcquire()) break;
                    var count = batch.Count.ToString(CultureInfo.InvariantCulture);
                    var held = batch.Count == 1 ? "message" : "messages";
                    var detail = directive ? ", including a directive" : "";
                    await ObserveAttachAsync(async token =>
                    {
                        if (await loop.TellHumanAsync(MessageType.Info,
                            $"{loop.agent.Name} is attached with {count} {held} waiting{detail}. Exit the attached CLI to let the runner resume.", token))
                        {
                            notified = true;
                            directiveNotified = directive;
                        }
                    }, ct);
                }
                if (!await loop.PollUntilAsync(TryAcquire, loop.timings.AttachRefresh, loop.time.GetTimestamp(), ct) || session is not null) break;
                var wasEmpty = batch.Count == 0;
                await ObserveAttachAsync(async token => { batch = await loop.StillUnackedAsync(batch, token); }, ct);
                if (wasEmpty) since = loop.time.GetTimestamp();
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
                loop.Log("attach_observation_timeout");
            }
        }

        /// <summary>At most maxTurnsPerHour turns in any window (FR-011): pause, tell human once, resume when allowed.</summary>
        public async Task<List<MessageDto>?> RespectRateLimitAsync(List<MessageDto> batch, CancellationToken ct)
        {
            var recent = loop.RecentStarts();
            if (recent.Count < loop.agent.MaxTurnsPerHour)
            {
                return batch;
            }
            var until = recent.Min() + loop.timings.RateWindow;
            loop.Save(loop.state with { State = RunnerStatus.Paused, Since = loop.time.GetUtcNow(), TurnStarts = recent });
            loop.Log("paused", new JsonObject { ["until"] = until.UtcDateTime.ToString("O", CultureInfo.InvariantCulture) });
            await loop.TellHumanAsync(MessageType.Info,
                $"Runner of {loop.agent.Name} paused: {loop.agent.MaxTurnsPerHour.ToString(CultureInfo.InvariantCulture)} turns in the last " +
                $"{loop.timings.RateWindow.TotalMinutes.ToString(CultureInfo.InvariantCulture)} minutes (maxTurnsPerHour). " +
                $"It resumes by itself at {until.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} UTC.", ct);
            while (loop.RecentStarts() is { } starts && starts.Count >= loop.agent.MaxTurnsPerHour)
            {
                var wait = starts.Min() + loop.timings.RateWindow - loop.time.GetUtcNow();
                if (!await loop.PollUntilAsync(loop.files.IsSessionLocked, wait, loop.time.GetTimestamp(), ct)) return null;
                if (!loop.files.IsSessionLocked()) continue;

                // Observe the whole attach, even if the limit expires meanwhile. Release the lock
                // immediately on detach so another attach can start during the remaining pause.
                var (session, refreshed, _) = await AcquireSessionAsync(batch, ct, rateLimited: true);
                if (session is null) return null;
                session.Dispose();
                batch = refreshed;
            }
            loop.Log("resumed");
            return batch;
        }
    }
}
