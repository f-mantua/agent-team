using System.Text.Json;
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

    /// <summary>How many permission requests are kept; an open one is never dropped.</summary>
    public const int PermissionLimit = 200;

    /// <summary>Where the feed reads from: the server (<see cref="ServerSource"/>) or a test fake.</summary>
    public interface ISource
    {
        Task<BoardViewDto> BoardAsync(CancellationToken ct);

        /// <summary>The newest messages of the project (at most <see cref="ProjectSnapshot.FeedLimit"/>), oldest first.</summary>
        Task<IReadOnlyList<MessageDto>> FeedAsync(CancellationToken ct);

        /// <summary>The newest permission requests of the project (at most <see cref="PermissionLimit"/>), open and closed.</summary>
        Task<IReadOnlyList<PermissionDto>> PermissionsAsync(CancellationToken ct);

        /// <summary>The events after <paramref name="lastEventId"/> (all of them when null); a drop throws.</summary>
        IAsyncEnumerable<EventDto> EventsAsync(string? lastEventId, CancellationToken ct);
    }

    private readonly Lock gate = new();
    private readonly List<MessageDto> feed = [];
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, PermissionDto> permissions = new(StringComparer.Ordinal); // ids sort by time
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
        var asked = await source.PermissionsAsync(ct);
        MessageDto[] messages;
        PermissionDto[] requests;
        int trimmed;
        lock (gate)
        {
            Add(recent);
            permissions.Clear(); // what closed while there was no connection
            foreach (var request in asked)
            {
                Put(request);
            }
            messages = [.. feed];
            requests = [.. permissions.Values];
            trimmed = hidden;
        }
        publish(s => s with { State = ProjectState.Online, Board = board, Error = null, Feed = messages, FeedHidden = trimmed, Permissions = requests });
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
                    if (e.Kind is EventKinds.PermissionRequested or EventKinds.PermissionChanged
                        && e.Data.Deserialize<PermissionDto>(TeamJson.Options) is { } request)
                    {
                        Put(request);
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

    /// <summary>
    /// Adds or updates a permission request (under <see cref="gate"/>). The stream repeats events older than the first page:
    /// they do not take a request back to an earlier state.
    /// </summary>
    private void Put(PermissionDto request)
    {
        if (permissions.TryGetValue(request.Id, out var known) && Stage(known.State) > Stage(request.State))
        {
            return;
        }
        permissions[request.Id] = request;
        if (permissions.Count > PermissionLimit && permissions.Values.FirstOrDefault(p => Stage(p.State) == 2) is { } oldest)
        {
            permissions.Remove(oldest.Id);
        }

        static int Stage(PermissionState state) => state switch
        {
            PermissionState.Lead => 0,
            PermissionState.Undo or PermissionState.Human => 1,
            _ => 2,
        };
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
                PermissionDto[] requests;
                int trimmed;
                lock (gate)
                {
                    if (!dirty)
                    {
                        continue;
                    }
                    dirty = false;
                    messages = [.. feed];
                    requests = [.. permissions.Values];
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
                publish(s => s with { Board = board ?? s.Board, Feed = messages, FeedHidden = trimmed, Permissions = requests });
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

        public async Task<IReadOnlyList<PermissionDto>> PermissionsAsync(CancellationToken ct)
        {
            using var api = TeamApiClient.Create(env, project.Server, token);
            return await api.RecentPermissionsAsync(project.ProjectId, PermissionLimit, ct);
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
