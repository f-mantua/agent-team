using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>WebBoardService view (data-model.md BoardView) and feed (data-model.md "Feed query").</summary>
public class WebBoardServiceTests
{
    private static async Task<Team1> BoardTeamAsync()
    {
        var t = await Team1.CreateAsync(("tl", "lead", "default"), ("fe-lead", "lead", "frontend"), ("dev-1", "dev", "default"),
            ("tester", "tester", "default"));
        await t.Core.Teams.SetLeadAsync(t["human"], "default", "tl");
        await t.Core.Teams.SetLeadAsync(t["human"], "frontend", "fe-lead");
        return t;
    }

    private static Task<TaskDto> AddAsync(Team1 t, string title, IReadOnlyList<string>? dependsOn = null, string? team = null) =>
        t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = title, DependsOn = dependsOn, Team = team });

    // ---------- tasks and teams (US1) ----------

    [Fact]
    public async Task View_has_project_all_tasks_teams_with_leads_and_last_event()
    {
        var t = await BoardTeamAsync();
        var t1 = await AddAsync(t, "Login");
        await AddAsync(t, "Header", team: "frontend");
        await t.Core.Tasks.ClaimAsync(t["dev-1"], t1.Number);
        await t.Core.Tasks.UpdateStatusAsync(t["dev-1"], t1.Number,
            new UpdateTaskStatusRequest { Status = TaskState.Blocked, Reason = "API missing" });

        var view = await t.Core.WebBoard.GetViewAsync(t["human"]);

        Assert.Equal(t.ProjectId, view.Project.Id);
        Assert.Equal("shop", view.Project.Name);
        Assert.Equal(t.H.Time.GetUtcNow(), view.GeneratedAt);
        Assert.Equal(["T-1", "T-2"], view.Tasks.Select(x => x.Number));
        var login = view.Tasks[0];
        Assert.Equal(TaskState.Blocked, login.Status);
        Assert.Equal("dev-1", login.Assignee);
        Assert.Equal("API missing", login.BlockedReason);
        Assert.Equal("frontend", view.Tasks[1].Team);
        Assert.Equal([("default", "tl"), ("frontend", "fe-lead")], view.Teams.Select(x => (x.Name, x.Lead)));
        var last = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000))[^1];
        Assert.Equal(last.Id, view.LastEventId);
    }

    [Fact]
    public async Task Open_dependencies_are_the_numbers_of_dependencies_not_done()
    {
        var t = await BoardTeamAsync();
        var t1 = await AddAsync(t, "Schema");
        var t2 = await AddAsync(t, "API");
        await AddAsync(t, "UI", dependsOn: [t1.Number, t2.Number]);
        await t.Core.Tasks.ClaimAsync(t["dev-1"], t1.Number);
        await t.Core.Tasks.UpdateStatusAsync(t["dev-1"], t1.Number, new UpdateTaskStatusRequest { Status = TaskState.Review });
        await t.Core.Tasks.UpdateStatusAsync(t["tl"], t1.Number, new UpdateTaskStatusRequest { Status = TaskState.Done });

        var view = await t.Core.WebBoard.GetViewAsync(t["human"]);

        var ui = view.Tasks.Single(x => x.Number == "T-3");
        Assert.Equal([t1.Id, t2.Id], ui.DependsOn);
        Assert.Equal(["T-2"], ui.OpenDependencies);
        Assert.Empty(view.Tasks.Single(x => x.Number == "T-1").OpenDependencies);
    }

    [Fact]
    public async Task Each_task_has_its_comment_count()
    {
        var t = await BoardTeamAsync();
        var t1 = await AddAsync(t, "Login");
        var t2 = await AddAsync(t, "Header");
        await t.Core.Comments.AddAsync(t["human"], t1.Number, new AddCommentRequest { Body = "one" });
        await t.Core.Comments.AddAsync(t["dev-1"], t1.Number, new AddCommentRequest { Body = "two" });

        var view = await t.Core.WebBoard.GetViewAsync(t["human"]);

        Assert.Equal(2, view.Tasks.Single(x => x.Number == t1.Number).CommentCount);
        Assert.Equal(0, view.Tasks.Single(x => x.Number == t2.Number).CommentCount);
    }

    [Fact]
    public async Task Only_the_human_can_read_the_view()
    {
        var t = await BoardTeamAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() => t.Core.WebBoard.GetViewAsync(t["tl"]));

        Assert.Equal(ErrorCodes.HumanOnly, ex.Code);
    }

    // ---------- agents (US2) ----------

    [Fact]
    public async Task View_agents_have_current_tasks_reservations_unacked_counts_and_attention()
    {
        var t = await Team1.CreateAsync(("tl", "lead", "default"), ("dev-1", "dev", "default"), ("dev-2", "dev", "default"),
            ("tester", "tester", "default"), ("gone", "dev", "default"));
        await t.Core.Teams.SetLeadAsync(t["human"], "default", "tl");
        await t.Core.Agents.LeaveAsync(t["gone"]);
        var t1 = await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Login" });
        await t.Core.Tasks.ClaimAsync(t["dev-1"], t1.Number);
        await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Logout", Assignee = "dev-1" }); // todo: not current
        var reservation = await t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["src/auth/**"] });
        await t.SendAsync("dev-1", "tester", "ready for test");
        await t.SendAsync("tl", "dev-2", "status?");
        await t.Core.Messaging.InboxAsync(t["tester"]); // delivered, not acknowledged

        // 11 minutes later only dev-2 has not been active.
        t.H.Time.Advance(AgentTeam.Core.Services.AgentService.OfflineAfter + TimeSpan.FromMinutes(1));
        await t.Core.Agents.SetStatusAsync(t["tl"], AgentStatus.Idle);
        await t.Core.Agents.SetStatusAsync(t["dev-1"], AgentStatus.Busy);
        using var stopWait = new CancellationTokenSource();
        var wait = t.Core.Messaging.WaitAsync(t["tester"], TimeSpan.FromMinutes(5), stopWait.Token);

        var view = await t.Core.WebBoard.GetViewAsync(t["human"]);
        await stopWait.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);

        Assert.Equal(["dev-1", "dev-2", "tester", "tl"], view.Agents.Select(a => a.Name));
        var agents = view.Agents.ToDictionary(a => a.Name);

        var dev1 = agents["dev-1"];
        Assert.Equal(AgentStatus.Busy, dev1.Status);
        Assert.Equal("dev-1@default", dev1.Address);
        Assert.Equal(CliKind.Copilot, dev1.CliKind);
        Assert.Equal(["T-1"], dev1.CurrentTasks);
        var r = Assert.Single(dev1.Reservations);
        Assert.Equal(reservation.Id, r.Id);
        Assert.Equal(["src/auth/**"], r.Patterns);
        Assert.Equal(1, dev1.UnackedCount); // the T-2 assignment
        Assert.True(dev1.NeedsAttention);
        Assert.Equal(AttentionReason.UnreadNotWaiting, dev1.AttentionReason);

        var dev2 = agents["dev-2"];
        Assert.Equal(AgentStatus.Offline, dev2.Status);
        Assert.Equal(1, dev2.UnackedCount);
        Assert.True(dev2.NeedsAttention);
        Assert.Equal(AttentionReason.Offline, dev2.AttentionReason);

        var tester = agents["tester"];
        Assert.Equal(AgentStatus.Waiting, tester.Status);
        Assert.Equal(1, tester.UnackedCount);
        Assert.False(tester.NeedsAttention);
        Assert.Null(tester.AttentionReason);

        var tl = agents["tl"];
        Assert.Equal(AgentStatus.Idle, tl.Status);
        Assert.Empty(tl.CurrentTasks);
        Assert.Empty(tl.Reservations);
        Assert.Equal(0, tl.UnackedCount);
        Assert.False(tl.NeedsAttention);
        Assert.Null(tl.AttentionReason);
    }

    [Fact]
    public async Task Reading_the_view_changes_no_receipt()
    {
        var t = await BoardTeamAsync();
        var sent = await t.SendAsync("human", "dev-1", "please start");

        await t.Core.WebBoard.GetViewAsync(t["human"]);
        await t.Core.WebBoard.GetViewAsync(t["human"]);

        var receipt = Assert.Single((await t.Core.Messaging.GetAsync(t["human"], sent.Message.Id)).Receipts!);
        Assert.Null(receipt.DeliveredAt);
        Assert.Null(receipt.AckedAt);
        Assert.Single(await t.Core.Messaging.WaitAsync(t["dev-1"], TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }

    // ---------- feed (US4) ----------

    private static Task<IReadOnlyList<MessageDto>> FeedAsync(Team1 t, MessageQuery query, string who = "human") =>
        t.Core.WebBoard.QueryMessagesAsync(t[who], query);

    [Fact]
    public async Task Feed_lists_all_project_messages_newest_first_with_paging()
    {
        var t = await BoardTeamAsync();
        var ids = new List<string>();
        for (var i = 1; i <= 5; i++)
        {
            ids.Add((await t.SendAsync("dev-1", "tester", $"m{i}")).Message.Id);
        }

        var page1 = await FeedAsync(t, new MessageQuery { Limit = 2 });
        var page2 = await FeedAsync(t, new MessageQuery { Limit = 2, Before = page1[^1].Id });
        var page3 = await FeedAsync(t, new MessageQuery { Limit = 2, Before = page2[^1].Id });

        Assert.Equal(["m5", "m4"], page1.Select(m => m.Body));
        Assert.Equal(["m3", "m2"], page2.Select(m => m.Body));
        Assert.Equal(["m1"], page3.Select(m => m.Body));
        Assert.Equal(5, (await FeedAsync(t, new MessageQuery())).Count);
        Assert.Equal(["tester@default"], page1[0].Recipients);
    }

    [Fact]
    public async Task Feed_filters_by_agent_as_sender_or_recipient_thread_and_type()
    {
        var t = await BoardTeamAsync();
        await t.SendAsync("dev-1", "tester", "handoff", type: MessageType.Handoff, thread: "login");
        await t.SendAsync("tester", "dev-1", "bug", type: MessageType.Bug, thread: "login");
        await t.SendAsync("tl", "dev-1", "status?", thread: "standup");
        await t.SendAsync("human", "tl", "directive", type: MessageType.Directive);

        Assert.Equal(["bug", "handoff"], (await FeedAsync(t, new MessageQuery { Agent = "tester" })).Select(m => m.Body));
        Assert.Equal(["status?", "bug", "handoff"], (await FeedAsync(t, new MessageQuery { Agent = "dev-1" })).Select(m => m.Body));
        Assert.Equal(["directive", "status?"], (await FeedAsync(t, new MessageQuery { Agent = "tl" })).Select(m => m.Body));
        Assert.Equal(["directive"], (await FeedAsync(t, new MessageQuery { Agent = "human" })).Select(m => m.Body));
        Assert.Equal(["bug", "handoff"], (await FeedAsync(t, new MessageQuery { Thread = "login" })).Select(m => m.Body));
        Assert.Equal(["bug"], (await FeedAsync(t, new MessageQuery { Type = MessageType.Bug })).Select(m => m.Body));
        Assert.Equal(["bug"], (await FeedAsync(t, new MessageQuery { Agent = "dev-1", Thread = "login", Type = MessageType.Bug })).Select(m => m.Body));
        Assert.Empty(await FeedAsync(t, new MessageQuery { Agent = "ghost" }));
    }

    [Fact]
    public async Task Feed_task_filter_matches_task_refs_and_the_comment_thread()
    {
        var t = await BoardTeamAsync();
        var task = await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Login", Assignee = "dev-1" }); // task message, ref T-1
        await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest { Title = "Other", Assignee = "dev-1" });             // ref T-2
        await t.Core.Messaging.SendAsync(t["dev-1"], new SendMessageRequest
        {
            To = ["tester"], Type = MessageType.Handoff, Body = "ready", Refs = [new RefDto { Kind = RefKind.Task, Value = "T-1" }],
        });
        await t.Core.Messaging.SendAsync(t["dev-1"], new SendMessageRequest
        {
            To = ["tester"], Type = MessageType.Info, Body = "by id", Refs = [new RefDto { Kind = RefKind.Task, Value = task.Id }],
        });
        await t.Core.Comments.AddAsync(t["human"], "T-1", new AddCommentRequest { Body = "nice" });
        await t.SendAsync("dev-1", "tester", "unrelated", thread: "T-1x");

        var byNumber = await FeedAsync(t, new MessageQuery { Task = "T-1" });
        var byId = await FeedAsync(t, new MessageQuery { Task = task.Id });

        Assert.Equal(["[T-1 Login] nice", "by id", "ready", "You have been assigned T-1: Login"], byNumber.Select(m => m.Body));
        Assert.Equal(byNumber.Select(m => m.Id), byId.Select(m => m.Id));
        Assert.Equal(ErrorCodes.TaskNotFound,
            (await Assert.ThrowsAsync<TeamException>(() => FeedAsync(t, new MessageQuery { Task = "T-99" }))).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public async Task Feed_limit_must_be_1_to_200(int limit)
    {
        var t = await BoardTeamAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() => FeedAsync(t, new MessageQuery { Limit = limit }));

        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Equal("limit", ex.Details!["field"]!.GetValue<string>());
    }

    [Fact]
    public async Task Feed_is_human_only_and_changes_no_receipt()
    {
        var t = await BoardTeamAsync();
        var sent = await t.SendAsync("tl", "dev-1", "please start");

        Assert.Equal(ErrorCodes.HumanOnly,
            (await Assert.ThrowsAsync<TeamException>(() => FeedAsync(t, new MessageQuery(), who: "tl"))).Code);
        Assert.Single(await FeedAsync(t, new MessageQuery()));
        Assert.Single(await FeedAsync(t, new MessageQuery { Agent = "dev-1" }));

        var receipt = Assert.Single((await t.Core.Messaging.GetAsync(t["human"], sent.Message.Id)).Receipts!);
        Assert.Null(receipt.DeliveredAt);
        Assert.Null(receipt.AckedAt);
    }
}
