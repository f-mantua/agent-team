using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Console.Model;

/// <summary>
/// 006 T031: one project's board and feed, live (research R4, data-model.md `Project connection`): a board snapshot and
/// the newest messages, then the event stream from the board's last event; an event only marks the
/// project dirty, and a dirty project gets one new snapshot per <see cref="RefreshInterval"/>. A failed connection is
/// <see cref="ProjectState.Offline"/> (the last snapshot stays) and is retried after 1, 2, 4 … 30 s. The folder is
/// checked before each connection and every <see cref="FolderCheckInterval"/>: missing → folderNotFound, holding
/// another project → mismatch (never followed). Changes go out through <c>publish</c>, which the console runs on the
/// UI thread; projects are independent (one feed each).
/// </summary>
public sealed class ProjectFeed(KnownProject project, ProjectFeed.ISource source, TimeProvider time,
    Action<Func<ProjectSnapshot, ProjectSnapshot>> publish)
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan FolderCheckInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    /// <summary>Where the feed reads from: the server (<see cref="ServerSource"/>) or a test fake.</summary>
    public interface ISource
    {
        Task<BoardViewDto> BoardAsync(CancellationToken ct);

        /// <summary>The newest messages of the project (at most <see cref="ProjectSnapshot.FeedLimit"/>), oldest first.</summary>
        Task<IReadOnlyList<MessageDto>> FeedAsync(CancellationToken ct);

        /// <summary>The events after <paramref name="lastEventId"/> (all of them when null); a drop throws.</summary>
        IAsyncEnumerable<EventDto> EventsAsync(string? lastEventId, CancellationToken ct);
    }

    private readonly Lock gate = new();
    private readonly List<MessageDto> feed = [];
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private int hidden;
    private bool dirty;

    public async Task RunAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(1);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (FolderProblem() is { } problem)
                {
                    publish(s => s with { State = problem });
                    await Task.Delay(FolderCheckInterval, time, ct);
                    continue;
                }
                publish(s => s with { State = s.Board is null ? ProjectState.Connecting : s.State });
                using var connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ProjectState? folderLost = null;
                var folderWatch = WatchFolderAsync(p => folderLost = p, connection);
                try
                {
                    await ConnectAsync(() => backoff = TimeSpan.FromSeconds(1), connection.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && folderLost is not null)
                {
                    await folderWatch;
                    continue; // the folder check published its state; it is checked again at the next round
                }
                catch (Exception ex) when (ex is CliException or HttpRequestException or IOException
                    or System.Text.Json.JsonException)
                {
                    var message = ex.Message;
                    publish(s => s with { State = ProjectState.Offline, Error = message });
                }
                finally
                {
                    await connection.CancelAsync();
                    await folderWatch;
                }
                await Task.Delay(backoff, time, ct);
                backoff = backoff * 2 > MaxBackoff ? MaxBackoff : backoff * 2;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private async Task ConnectAsync(Action connected, CancellationToken ct)
    {
        // Board first, then the feed, then the stream from the board's last event: a message in between comes twice
        // and is kept once (by id); none is missed.
        var board = await source.BoardAsync(ct);
        var recent = await source.FeedAsync(ct);
        MessageDto[] messages;
        int trimmed;
        lock (gate)
        {
            Add(recent);
            messages = [.. feed];
            trimmed = hidden;
        }
        publish(s => s with { State = ProjectState.Online, Board = board, Error = null, Feed = messages, FeedHidden = trimmed });
        connected();
        using var refresh = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var refresher = RefreshAsync(refresh.Token);
        try
        {
            await foreach (var e in source.EventsAsync(board.LastEventId, ct))
            {
                lock (gate)
                {
                    if (e.Message is { } message)
                    {
                        Add([message]);
                    }
                    dirty = true;
                }
            }
        }
        finally
        {
            await refresh.CancelAsync();
            await refresher;
        }
    }

    /// <summary>Adds messages not seen yet, keeping the newest <see cref="ProjectSnapshot.FeedLimit"/> (under <see cref="gate"/>).</summary>
    private void Add(IEnumerable<MessageDto> messages)
    {
        foreach (var message in messages)
        {
            if (seen.Add(message.Id))
            {
                feed.Add(message);
            }
        }
        if (feed.Count > ProjectSnapshot.FeedLimit)
        {
            hidden += feed.Count - ProjectSnapshot.FeedLimit;
            feed.RemoveRange(0, feed.Count - ProjectSnapshot.FeedLimit);
        }
    }

    /// <summary>At most one new snapshot (board + feed) per <see cref="RefreshInterval"/>, only when something changed.</summary>
    private async Task RefreshAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(RefreshInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                MessageDto[] messages;
                int trimmed;
                lock (gate)
                {
                    if (!dirty)
                    {
                        continue;
                    }
                    dirty = false;
                    messages = [.. feed];
                    trimmed = hidden;
                }
                BoardViewDto? board = null;
                try
                {
                    board = await source.BoardAsync(ct);
                }
                catch (Exception ex) when (ex is CliException or HttpRequestException or IOException)
                {
                    // The stream decides about offline; the feed is still shown.
                }
                publish(s => s with { Board = board ?? s.Board, Feed = messages, FeedHidden = trimmed });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>Every <see cref="FolderCheckInterval"/> while connected: a folder problem publishes its state and ends the connection.</summary>
    private async Task WatchFolderAsync(Action<ProjectState> lost, CancellationTokenSource connection)
    {
        using var timer = new PeriodicTimer(FolderCheckInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(connection.Token))
            {
                if (FolderProblem() is { } problem)
                {
                    lost(problem);
                    publish(s => s with { State = problem });
                    await connection.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private ProjectState? FolderProblem()
    {
        try
        {
            if (!Directory.Exists(project.Folder) || !File.Exists(ProjectConfig.PathIn(project.Folder)))
            {
                return ProjectState.FolderNotFound;
            }
            return ProjectConfig.Find(project.Folder) is { } found && found.Config.ProjectId == project.ProjectId
                ? null
                : ProjectState.Mismatch;
        }
        catch (Exception ex) when (ex is CliException or IOException or UnauthorizedAccessException)
        {
            return ProjectState.FolderNotFound;
        }
    }

    /// <summary>The real source: the project's server with the human token (board view and SSE events).</summary>
    public sealed class ServerSource(CliEnvironment env, KnownProject project, string token) : ISource
    {
        public async Task<BoardViewDto> BoardAsync(CancellationToken ct)
        {
            using var api = TeamApiClient.Create(env, project.Server, token);
            return await api.GetBoardViewAsync(project.ProjectId, ct);
        }

        public async Task<IReadOnlyList<MessageDto>> FeedAsync(CancellationToken ct)
        {
            using var api = TeamApiClient.Create(env, project.Server, token);
            return await api.GetFeedAsync(project.ProjectId, ProjectSnapshot.FeedLimit, ct);
        }

        public async IAsyncEnumerable<EventDto> EventsAsync(string? lastEventId,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            using var api = TeamApiClient.Create(env, project.Server, token, streaming: true);
            await foreach (var e in api.StreamEventsAsync(project.ProjectId, "", lastEventId, () => { }, ct))
            {
                yield return e;
            }
        }
    }
}
