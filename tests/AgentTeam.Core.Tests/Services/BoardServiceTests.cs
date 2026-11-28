using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>BoardService view (data-model.md BoardView) and feed (data-model.md "Feed query").</summary>
public class BoardServiceTests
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

        var view = await t.Core.Board.GetViewAsync(t["human"]);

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

        var view = await t.Core.Board.GetViewAsync(t["human"]);

        var ui = view.Tasks.Single(x => x.Number == "T-3");
        Assert.Equal([t1.Id, t2.Id], ui.DependsOn);
        Assert.Equal(["T-2"], ui.OpenDependencies);
        Assert.Empty(view.Tasks.Single(x => x.Number == "T-1").OpenDependencies);
    }

    [Fact]
    public async Task Only_the_human_can_read_the_view()
    {
        var t = await BoardTeamAsync();

        var ex = await Assert.ThrowsAsync<TeamException>(() => t.Core.Board.GetViewAsync(t["tl"]));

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

        var view = await t.Core.Board.GetViewAsync(t["human"]);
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

        await t.Core.Board.GetViewAsync(t["human"]);
        await t.Core.Board.GetViewAsync(t["human"]);

        var receipt = Assert.Single((await t.Core.Messaging.GetAsync(t["human"], sent.Message.Id)).Receipts!);
        Assert.Null(receipt.DeliveredAt);
        Assert.Null(receipt.AckedAt);
        Assert.Single(await t.Core.Messaging.WaitAsync(t["dev-1"], TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }
}
