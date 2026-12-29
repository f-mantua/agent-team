using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T026: one project's live board and feed (data-model.md `Project connection`, research R4).</summary>
public sealed class ProjectFeedTests : IAsyncDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
    const string Pid = "01JPROJECT0000000000000001";

    readonly TempDirs dirs = new();
    /// <summary>The fake clock, with the one-time waits (Task.Delay) started on it so far.</summary>
    sealed class RecordingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        public ConcurrentQueue<TimeSpan> Delays { get; } = new();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (period == Timeout.InfiniteTimeSpan)
            {
                Delays.Enqueue(dueTime); // after the timer exists: from here on an advance reaches it
            }
            return timer;
        }
    }

    readonly RecordingClock time = new(T0);
    readonly FakeSource source = new();
    readonly CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
    ProjectSnapshot snapshot = ProjectSnapshot.Initial;
    int published;
    Task? running;

    public ProjectFeedTests() =>
        new ProjectConfig { ProjectId = Pid, Name = "shop", Server = "http://127.0.0.1:5199" }.Save(dirs.Project);

    public async ValueTask DisposeAsync()
    {
        await cts.CancelAsync();
        if (running is not null)
        {
            await running.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        cts.Dispose();
        dirs.Dispose();
    }

    /// <summary>Board snapshots on demand; each connection's events come from a channel the test writes.</summary>
    sealed class FakeSource : ProjectFeed.ISource
    {
        int boardVersion;
        public ConcurrentQueue<DateTimeOffset> BoardCalls { get; } = new();
        public ConcurrentQueue<string?> Connections { get; } = new();
        public Func<Exception?> BoardFailure { get; set; } = () => null;
        public Channel<EventDto> Events { get; private set; } = Channel.CreateUnbounded<EventDto>();
        public TimeProvider Clock { get; set; } = TimeProvider.System;

        public int BoardVersion => boardVersion;

        public Task<BoardViewDto> BoardAsync(CancellationToken ct)
        {
            BoardCalls.Enqueue(Clock.GetUtcNow());
            if (BoardFailure() is { } error)
            {
                return Task.FromException<BoardViewDto>(error);
            }
            var version = Interlocked.Increment(ref boardVersion);
            return Task.FromResult(new BoardViewDto
            {
                Project = new ProjectDto { Id = Pid, Name = "shop", CreatedAt = T0, Board = new BoardConfigDto() },
                GeneratedAt = T0,
                LastEventId = "v" + version,
            });
        }

        public List<MessageDto> Recent { get; } = [];

        public Task<IReadOnlyList<MessageDto>> FeedAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MessageDto>>([.. Recent]);

        public List<PermissionDto> Requests { get; } = [];

        public Task<IReadOnlyList<PermissionDto>> PermissionsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<PermissionDto>>([.. Requests]);

        public async IAsyncEnumerable<EventDto> EventsAsync(string? lastEventId, [EnumeratorCancellation] CancellationToken ct)
        {
            Connections.Enqueue(lastEventId);
            await foreach (var e in Events.Reader.ReadAllAsync(ct))
            {
                yield return e;
            }
            throw new CliException(ErrorCodes.ServerUnreachable, "stream closed by the server");
        }

        /// <summary>Ends the current connection with a failure; the next one reads a fresh channel.</summary>
        public void Drop()
        {
            var old = Events;
            Events = Channel.CreateUnbounded<EventDto>();
            old.Writer.Complete();
        }
    }

    static EventDto Message(int n) => new()
    {
        Id = $"e{n:D5}", At = T0, Actor = "be-dev", Kind = "message.sent",
        Message = new MessageDto
        {
            Id = $"m{n:D5}", ProjectId = Pid, From = "be-dev", To = ["human"], Type = MessageType.Info, Thread = "t",
            Body = $"body {n}", CreatedAt = T0,
        },
    };

    static EventDto TaskMoved(int n) => new() { Id = $"e{n:D5}", At = T0, Actor = "be-dev", Kind = "task.moved", SubjectId = "T-1" };

    void Start(string? folder = null)
    {
        source.Clock = time;
        var project = new KnownProject(Pid, "shop", folder ?? dirs.Project, "http://127.0.0.1:5199", T0);
        var feed = new ProjectFeed(project, source, time, change =>
        {
            lock (source)
            {
                snapshot = change(snapshot);
                published++;
            }
        });
        running = feed.RunAsync(cts.Token);
    }

    ProjectSnapshot Snapshot()
    {
        lock (source)
        {
            return snapshot;
        }
    }

    int Published()
    {
        lock (source)
        {
            return published;
        }
    }

    static async Task Eventually(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            await Task.Delay(5);
        }
    }

    /// <summary>Lets the feed's tasks run to their next wait, without moving the clock.</summary>
    static Task Settle() => Task.Delay(50);

    /// <summary>
    /// Moves the clock by <paramref name="step"/> until <paramref name="condition"/> holds. A fixed settle time before one
    /// advance assumes the feed has already started its timer; under load it may not have, and a timer started after the
    /// advance never fires on a fake clock. Advancing again is harmless: nothing waits when nothing is pending.
    /// </summary>
    async Task AdvanceUntil(TimeSpan step, Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"timed out waiting for: {what}");
            time.Advance(step);
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task It_takes_the_board_and_the_newest_messages_then_reads_the_stream_from_the_boards_last_event()
    {
        source.Recent.AddRange([Message(1).Message!, Message(2).Message!]);
        Start();

        await Eventually(() => Snapshot().State == ProjectState.Online, "online");

        Assert.Equal("v1", Snapshot().Board!.LastEventId);
        Assert.Equal(["m00001", "m00002"], Snapshot().Feed.Select(m => m.Id));
        await Eventually(() => source.Connections.Count == 1, "stream opened");
        Assert.Equal(["v1"], source.Connections);
    }

    [Fact]
    public async Task A_message_both_in_the_first_page_and_in_the_stream_is_kept_once()
    {
        source.Recent.Add(Message(2).Message!);
        Start();
        await Eventually(() => source.Connections.Count == 1, "stream opened");

        await source.Events.Writer.WriteAsync(Message(2), cts.Token);
        await source.Events.Writer.WriteAsync(Message(3), cts.Token);

        await AdvanceUntil(TimeSpan.FromMilliseconds(500), () => Snapshot().Feed.Count == 2, "feed");
        Assert.Equal(["m00002", "m00003"], Snapshot().Feed.Select(m => m.Id));
    }

    [Fact]
    public async Task Events_are_coalesced_into_at_most_one_snapshot_per_500_ms()
    {
        Start();
        await Eventually(() => source.Connections.Count == 1, "stream opened");

        for (var i = 1; i <= 10; i++)
        {
            await source.Events.Writer.WriteAsync(i % 2 == 0 ? Message(i) : TaskMoved(i), cts.Token);
        }
        await Settle();
        Assert.Single(source.BoardCalls);
        await AdvanceUntil(TimeSpan.FromMilliseconds(500), () => source.BoardCalls.Count == 2 && Snapshot().Feed.Count == 5, "one refresh with the feed");
        var after = Published();
        time.Advance(TimeSpan.FromMilliseconds(500));
        await Settle();

        Assert.Equal(2, source.BoardCalls.Count); // nothing new: no refresh
        Assert.Equal(after, Published());
        Assert.Equal(["m00002", "m00004", "m00006", "m00008", "m00010"], Snapshot().Feed.Select(m => m.Id));
        Assert.Equal("v2", Snapshot().Board!.LastEventId);
    }

    [Fact]
    public async Task The_feed_keeps_the_newest_200_and_counts_the_others()
    {
        Start();
        await Eventually(() => source.Connections.Count == 1, "stream opened");

        for (var i = 1; i <= 250; i++)
        {
            await source.Events.Writer.WriteAsync(Message(i), cts.Token);
        }
        await AdvanceUntil(TimeSpan.FromMilliseconds(500), () => Snapshot().Feed.Count == 200 && Snapshot().FeedHidden == 50, "capped feed");

        Assert.Equal("m00051", Snapshot().Feed[0].Id);
        Assert.Equal("m00250", Snapshot().Feed[^1].Id);
    }

    static PermissionDto Permission(int n, PermissionState state) => new()
    {
        Id = $"r{n:D5}", Agent = "be-dev@default", Tool = "Bash", Request = "tool \"Bash\"", RouteReason = "x", State = state, CreatedAt = T0,
    };

    static EventDto Changed(int n, PermissionState state) => new()
    {
        Id = $"p{n:D5}", At = T0, Actor = "system", Kind = state == PermissionState.Lead ? EventKinds.PermissionRequested : EventKinds.PermissionChanged,
        SubjectId = $"r{n:D5}",
        Data = System.Text.Json.JsonSerializer.SerializeToNode(Permission(n, state), TeamJson.Options)!.AsObject(),
    };

    (string Id, PermissionState State)[] Requests() => [.. Snapshot().Permissions.Select(p => (p.Id, p.State))];

    /// <summary>010 T024.</summary>
    [Fact]
    public async Task Permission_requests_come_with_the_first_page_and_follow_their_events()
    {
        source.Requests.AddRange([Permission(2, PermissionState.Undo), Permission(1, PermissionState.Allowed)]); // newest first
        Start();
        await Eventually(() => source.Connections.Count == 1, "stream opened");
        Assert.Equal([("r00001", PermissionState.Allowed), ("r00002", PermissionState.Undo)], Requests());

        // The stream starts at the board's last event, which is older than the page: it repeats what is already known.
        await source.Events.Writer.WriteAsync(Changed(1, PermissionState.Lead), cts.Token);
        await source.Events.Writer.WriteAsync(Changed(2, PermissionState.Lead), cts.Token);
        await source.Events.Writer.WriteAsync(Changed(3, PermissionState.Lead), cts.Token);
        await AdvanceUntil(TimeSpan.FromMilliseconds(500), () => Requests().Length == 3, "the new request");
        Assert.Equal([PermissionState.Allowed, PermissionState.Undo, PermissionState.Lead], Requests().Select(r => r.State));

        await source.Events.Writer.WriteAsync(Changed(2, PermissionState.Blocked), cts.Token);
        await AdvanceUntil(TimeSpan.FromMilliseconds(500), () => Requests()[1].State == PermissionState.Blocked, "the block");
    }

    [Fact]
    public async Task Only_closed_requests_are_dropped_to_keep_the_newest_200()
    {
        source.Requests.Add(Permission(1, PermissionState.Undo));
        Start();
        await Eventually(() => source.Connections.Count == 1, "stream opened");

        for (var i = 2; i <= 250; i++)
        {
            await source.Events.Writer.WriteAsync(Changed(i, PermissionState.Denied), cts.Token);
        }
        await AdvanceUntil(TimeSpan.FromMilliseconds(500), () => Requests() is { Length: 200 } r && r[^1].Id == "r00250", "capped requests");

        Assert.Equal(("r00001", PermissionState.Undo), Requests()[0]);
    }

    [Fact]
    public async Task A_dropped_stream_is_offline_with_the_last_snapshot_and_reconnects_from_a_new_snapshot()
    {
        Start();
        await Eventually(() => source.Connections.Count == 1, "stream opened");
        await source.Events.Writer.WriteAsync(Message(1), cts.Token);
        await AdvanceUntil(TimeSpan.FromMilliseconds(500), () => Snapshot().Feed.Count == 1, "feed");

        source.Drop();
        await Eventually(() => Snapshot().State == ProjectState.Offline, "offline");
        Assert.Equal("v2", Snapshot().Board!.LastEventId); // last snapshot kept
        Assert.Contains("stream closed", Snapshot().Error, StringComparison.Ordinal);
        await AdvanceUntil(TimeSpan.FromSeconds(1), () => source.Connections.Count == 2, "reconnected after 1 s");

        Assert.Equal(["v1", "v3"], source.Connections);
        await Eventually(() => Snapshot().State == ProjectState.Online, "online again");
        Assert.Null(Snapshot().Error);
        Assert.Single(Snapshot().Feed); // not read twice
    }

    [Fact]
    public async Task Failed_connections_back_off_1_2_4_up_to_30_seconds()
    {
        source.BoardFailure = () => new CliException(ErrorCodes.ServerUnreachable, "connection refused");
        Start();
        await Eventually(() => source.BoardCalls.Count == 1, "first attempt");
        await Eventually(() => Snapshot().State == ProjectState.Offline, "offline");

        var waits = 0;
        foreach (var wait in new[] { 1, 2, 4, 8, 16, 30, 30 })
        {
            // Moving the clock before the feed has started its wait would lose the advance: see AdvanceUntil.
            waits++;
            await Eventually(() => time.Delays.Count == waits, $"the wait of {wait} s started");
            Assert.Equal(TimeSpan.FromSeconds(wait), time.Delays.Last());
            var calls = source.BoardCalls.Count;
            time.Advance(TimeSpan.FromSeconds(wait) - TimeSpan.FromMilliseconds(1));
            await Settle();
            Assert.Equal(calls, source.BoardCalls.Count);
            time.Advance(TimeSpan.FromMilliseconds(1));
            await Eventually(() => source.BoardCalls.Count == calls + 1, $"attempt after {wait} s");
        }
        Assert.Equal(ProjectState.Offline, Snapshot().State);
    }

    [Fact]
    public async Task A_missing_folder_is_folder_not_found_without_connecting_and_checked_again_every_10_s()
    {
        var folder = Path.Combine(dirs.Root, "moved");
        Start(folder);

        await Eventually(() => Snapshot().State == ProjectState.FolderNotFound, "folder not found");
        Assert.Empty(source.BoardCalls);

        new ProjectConfig { ProjectId = Pid, Name = "shop", Server = "http://127.0.0.1:5199" }.Save(Directory.CreateDirectory(folder).FullName);
        await Eventually(() => time.Delays.Count == 1, "the wait for the next check started");
        Assert.Equal(TimeSpan.FromSeconds(10), time.Delays.Last());
        time.Advance(TimeSpan.FromSeconds(10));
        await Eventually(() => Snapshot().State == ProjectState.Online, "online once the folder is back");
    }

    [Fact]
    public async Task A_folder_that_now_holds_another_project_is_a_mismatch_and_never_followed()
    {
        new ProjectConfig { ProjectId = "01JOTHER00000000000000000X", Name = "other", Server = "http://x" }.Save(dirs.Project);
        Start();

        await Eventually(() => Snapshot().State == ProjectState.Mismatch, "mismatch");
        time.Advance(TimeSpan.FromSeconds(30));
        await Settle();

        Assert.Empty(source.BoardCalls);
        Assert.Equal(ProjectState.Mismatch, Snapshot().State);
    }

    [Fact]
    public async Task A_folder_that_goes_away_while_online_stops_the_connection_within_10_s()
    {
        Start();
        await Eventually(() => Snapshot().State == ProjectState.Online, "online");

        // No wait here: the folder check's periodic timer is started before the connection, and it keeps a tick nobody awaits yet.
        File.Delete(ProjectConfig.PathIn(dirs.Project));
        time.Advance(TimeSpan.FromSeconds(10));

        await Eventually(() => Snapshot().State == ProjectState.FolderNotFound, "folder not found");
        Assert.Equal("v1", Snapshot().Board!.LastEventId); // the last snapshot stays visible
    }
}

/// <summary>006 T031: the real source against the in-process server, with the human token.</summary>
public sealed class ProjectFeedServerSourceTests : IAsyncLifetime
{
    CliHarness h = null!;
    ProjectFeed.ServerSource source = null!;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        var token = new CredentialStore(h.Dirs.DataDir).Get(pid, "human")!;
        source = new ProjectFeed.ServerSource(h.Environment(),
            new KnownProject(pid, "shop", h.Dirs.Project, "http://127.0.0.1:5199", DateTimeOffset.UtcNow), token);
    }

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    async Task SendAsync(string body)
    {
        var res = await h.RunAsync("--as", "be-dev", "send", "human", body);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    [Fact]
    public async Task Board_feed_and_stream_from_the_boards_last_event()
    {
        var ct = TestContext.Current.CancellationToken;
        await SendAsync("first");
        await SendAsync("second");

        var board = await source.BoardAsync(ct);
        var feed = await source.FeedAsync(ct);

        Assert.Equal("shop", board.Project.Name);
        Assert.Equal(["first", "second"], feed.Select(m => m.Body));
        Assert.Empty(await source.PermissionsAsync(ct));

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(TimeSpan.FromSeconds(10));
        var reading = Task.Run(async () =>
        {
            await foreach (var e in source.EventsAsync(board.LastEventId, stop.Token))
            {
                if (e.Message is { } m)
                {
                    return m.Body;
                }
            }
            return null;
        }, ct);
        await Task.Delay(200, ct);
        await SendAsync("third");

        Assert.Equal("third", await reading.WaitAsync(TimeSpan.FromSeconds(10), ct));
    }
}
