using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class TaskServiceTests
{
    // tl is the lead of the default team
    private static async Task<Team1> BoardTeamAsync()
    {
        var t = await Team1.CreateAsync(("tl", "lead", "default"), ("dev-1", "dev", "default"), ("tester", "tester", "default"));
        await t.Core.Teams.SetLeadAsync(t["human"], "default", "tl");
        return t;
    }

    private static Task<TaskDto> AddAsync(Team1 t, string title, string by = "tl", string? assignee = null, IReadOnlyList<string>? dependsOn = null) =>
        t.Core.Tasks.CreateAsync(t[by], new CreateTaskRequest { Title = title, Assignee = assignee, DependsOn = dependsOn });

    private static Task<TaskDto> MoveAsync(Team1 t, string who, string id, TaskState to, string? reason = null) =>
        t.Core.Tasks.UpdateStatusAsync(t[who], id, new UpdateTaskStatusRequest { Status = to, Reason = reason });

    [Fact]
    public async Task Create_numbers_tasks_and_records_history_and_event()
    {
        var t = await BoardTeamAsync();
        var t1 = await AddAsync(t, "Login");
        var t2 = await t.Core.Tasks.CreateAsync(t["tl"], new CreateTaskRequest
        {
            Title = "Logout",
            Description = "after login",
            DependsOn = [t1.Number],
            ExternalId = "42",
            ExternalUrl = "https://github.com/x/y/issues/42",
            Refs = [new RefDto { Kind = RefKind.Branch, Value = "feat/logout" }],
        });

        Assert.Equal("T-1", t1.Number);
        Assert.Equal("T-2", t2.Number);
        Assert.Equal(TaskState.Todo, t2.Status);
        Assert.Equal([t1.Id], t2.DependsOn);
        Assert.Equal("42", t2.ExternalId);
        Assert.Equal("tl", t2.CreatedBy);
        Assert.Equal(1, t2.Version);
        var shown = await t.Core.Tasks.GetAsync(t["dev-1"], "T-2");
        Assert.Equal(TaskState.Todo, Assert.Single(shown.History!).ToStatus);
        Assert.Contains(await t.Core.Events.ListAsync(t.ProjectId, null, 1000), e => e.Kind == EventKinds.TaskCreated && e.SubjectId == t2.Id);
    }

    [Fact]
    public async Task Create_validates_title_assignee_and_dependencies()
    {
        var t = await BoardTeamAsync();
        Assert.Equal(ErrorCodes.ValidationError, (await Assert.ThrowsAsync<TeamException>(() => AddAsync(t, ""))).Code);
        Assert.Equal(ErrorCodes.ValidationError, (await Assert.ThrowsAsync<TeamException>(() => AddAsync(t, new string('x', 201)))).Code);
        Assert.Equal(ErrorCodes.AgentNotFound, (await Assert.ThrowsAsync<TeamException>(() => AddAsync(t, "x", assignee: "ghost"))).Code);
        Assert.Equal(ErrorCodes.TaskNotFound, (await Assert.ThrowsAsync<TeamException>(() => AddAsync(t, "x", dependsOn: ["T-99"]))).Code);
    }

    [Fact]
    public async Task Assignment_sends_a_task_message_to_the_assignee()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login", assignee: "dev-1");

        var msg = Assert.Single(await t.Core.Messaging.InboxAsync(t["dev-1"]));
        Assert.Equal(MessageType.Task, msg.Type);
        Assert.Equal("T-1", msg.Thread);
        Assert.Contains(msg.Refs, r => r.Kind == RefKind.Task && r.Value == "T-1");

        var t2 = await AddAsync(t, "Logout");
        var assigned = await t.Core.Tasks.AssignAsync(t["tl"], t2.Number, "tester");
        Assert.Equal("tester", assigned.Assignee);
        Assert.Single(await t.Core.Messaging.InboxAsync(t["tester"]));
        Assert.Equal("dev-1", task.Assignee);
    }

    [Fact]
    public async Task Claim_takes_a_free_task_and_moves_it_to_doing()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login");

        var claimed = await t.Core.Tasks.ClaimAsync(t["dev-1"], task.Number);

        Assert.Equal("dev-1", claimed.Assignee);
        Assert.Equal(TaskState.Doing, claimed.Status);
        Assert.Equal(2, claimed.Version);
        var ex = await Assert.ThrowsAsync<TeamException>(() => t.Core.Tasks.ClaimAsync(t["tester"], task.Number));
        Assert.Equal(ErrorCodes.TaskAlreadyClaimed, ex.Code);
        Assert.Equal("dev-1", ex.Details!["assignee"]!.GetValue<string>());
    }

    [Fact]
    public async Task Transitions_follow_the_state_machine()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login", assignee: "dev-1");
        var id = task.Number;

        Assert.Equal(TaskState.Doing, (await MoveAsync(t, "dev-1", id, TaskState.Doing)).Status);
        Assert.Equal(TaskState.Review, (await MoveAsync(t, "dev-1", id, TaskState.Review)).Status);
        Assert.Equal(TaskState.Doing, (await MoveAsync(t, "tl", id, TaskState.Doing)).Status);
        Assert.Equal(TaskState.Review, (await MoveAsync(t, "dev-1", id, TaskState.Review)).Status);
        Assert.Equal(TaskState.Done, (await MoveAsync(t, "tl", id, TaskState.Done)).Status);
        Assert.Equal(ErrorCodes.InvalidTransition, (await Assert.ThrowsAsync<TeamException>(() => MoveAsync(t, "dev-1", id, TaskState.Review))).Code);
        Assert.Equal(TaskState.Todo, (await MoveAsync(t, "tl", id, TaskState.Todo)).Status);

        var history = (await t.Core.Tasks.GetAsync(t["tl"], id)).History!;
        Assert.Equal([TaskState.Todo, TaskState.Doing, TaskState.Review, TaskState.Doing, TaskState.Review, TaskState.Done, TaskState.Todo],
            history.Select(h => h.ToStatus));
    }

    [Fact]
    public async Task Todo_to_review_or_done_is_invalid()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login", assignee: "dev-1");
        Assert.Equal(ErrorCodes.InvalidTransition, (await Assert.ThrowsAsync<TeamException>(() => MoveAsync(t, "dev-1", task.Number, TaskState.Done))).Code);
        Assert.Equal(ErrorCodes.InvalidTransition, (await Assert.ThrowsAsync<TeamException>(() => MoveAsync(t, "dev-1", task.Number, TaskState.Todo))).Code);
    }

    [Fact]
    public async Task Moving_doing_back_to_todo_unassigns()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login");
        await t.Core.Tasks.ClaimAsync(t["dev-1"], task.Number);

        var back = await MoveAsync(t, "dev-1", task.Number, TaskState.Todo);

        Assert.Null(back.Assignee);
        Assert.Equal("tester", (await t.Core.Tasks.ClaimAsync(t["tester"], task.Number)).Assignee);
    }

    [Fact]
    public async Task Blocked_requires_reason_notifies_lead_and_returns_to_previous_state()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login");
        await t.Core.Tasks.ClaimAsync(t["dev-1"], task.Number);
        await t.Core.Messaging.AckAsync(t["tl"], [.. (await t.Core.Messaging.InboxAsync(t["tl"])).Select(m => m.Id)]);

        Assert.Equal(ErrorCodes.ValidationError, (await Assert.ThrowsAsync<TeamException>(() => MoveAsync(t, "dev-1", task.Number, TaskState.Blocked))).Code);
        var blocked = await MoveAsync(t, "dev-1", task.Number, TaskState.Blocked, "login API missing");
        Assert.Equal(TaskState.Blocked, blocked.Status);

        var note = Assert.Single(await t.Core.Messaging.InboxAsync(t["tl"]));
        Assert.Equal(MessageType.Status, note.Type);
        Assert.Contains("login API missing", note.Body);

        Assert.Equal(ErrorCodes.InvalidTransition, (await Assert.ThrowsAsync<TeamException>(() => MoveAsync(t, "dev-1", task.Number, TaskState.Review))).Code);
        Assert.Equal(TaskState.Doing, (await MoveAsync(t, "dev-1", task.Number, TaskState.Doing)).Status);
    }

    [Fact]
    public async Task Review_notifies_human_when_team_has_no_lead()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"));
        var task = await t.Core.Tasks.CreateAsync(t["human"], new CreateTaskRequest { Title = "Login", Assignee = "dev-1" });
        await MoveAsync(t, "dev-1", task.Number, TaskState.Doing);
        await MoveAsync(t, "dev-1", task.Number, TaskState.Review);

        var note = Assert.Single(await t.Core.Messaging.InboxAsync(t["human"]));
        Assert.Equal(MessageType.Status, note.Type);
        Assert.Contains("T-1", note.Body);
    }

    [Fact]
    public async Task Stale_expected_version_is_a_conflict()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login", assignee: "dev-1");
        await MoveAsync(t, "dev-1", task.Number, TaskState.Doing);

        var ex = await Assert.ThrowsAsync<TeamException>(() => t.Core.Tasks.UpdateStatusAsync(t["dev-1"], task.Number,
            new UpdateTaskStatusRequest { Status = TaskState.Review, ExpectedVersion = 1 }));
        Assert.Equal(ErrorCodes.VersionConflict, ex.Code);
    }

    [Fact]
    public async Task List_filters_and_mine()
    {
        var t = await BoardTeamAsync();
        await AddAsync(t, "A", assignee: "dev-1");
        await AddAsync(t, "B", assignee: "tester");
        var c = await AddAsync(t, "C");
        await t.Core.Tasks.ClaimAsync(t["dev-1"], c.Number);

        Assert.Equal(["T-1", "T-3"], (await t.Core.Tasks.ListAsync(t["dev-1"], mine: true)).Select(x => x.Number));
        Assert.Equal(["T-3"], (await t.Core.Tasks.ListAsync(t["tl"], status: TaskState.Doing)).Select(x => x.Number));
        Assert.Equal(["T-2"], (await t.Core.Tasks.ListAsync(t["tl"], assignee: "tester")).Select(x => x.Number));
        Assert.Equal(ErrorCodes.TaskNotFound, (await Assert.ThrowsAsync<TeamException>(() => t.Core.Tasks.GetAsync(t["tl"], "T-9"))).Code);
    }

    [Fact]
    public async Task StatusChangedAt_is_the_time_of_the_last_status_change()
    {
        var t = await BoardTeamAsync();
        var created = await AddAsync(t, "Login");
        Assert.Equal(created.CreatedAt, created.StatusChangedAt);

        t.H.Time.Advance(TimeSpan.FromMinutes(5));
        var claimed = await t.Core.Tasks.ClaimAsync(t["dev-1"], created.Number);
        var claimedAt = claimed.UpdatedAt;
        Assert.Equal(claimedAt, claimed.StatusChangedAt);

        // An assignment does not change the status: statusChangedAt stays.
        t.H.Time.Advance(TimeSpan.FromMinutes(5));
        var reassigned = await t.Core.Tasks.AssignAsync(t["tl"], created.Number, "tester");
        Assert.Equal(claimedAt, reassigned.StatusChangedAt);
        Assert.Equal(claimedAt, (await t.Core.Tasks.GetAsync(t["tl"], created.Number)).StatusChangedAt);
        Assert.Equal(claimedAt, Assert.Single(await t.Core.Tasks.ListAsync(t["tl"])).StatusChangedAt);
    }

    [Fact]
    public async Task BlockedReason_is_set_only_while_blocked()
    {
        var t = await BoardTeamAsync();
        var task = await AddAsync(t, "Login");
        await t.Core.Tasks.ClaimAsync(t["dev-1"], task.Number);
        Assert.Null((await t.Core.Tasks.GetAsync(t["tl"], task.Number)).BlockedReason);

        t.H.Time.Advance(TimeSpan.FromMinutes(1));
        var blocked = await MoveAsync(t, "dev-1", task.Number, TaskState.Blocked, "login API missing");
        Assert.Equal("login API missing", blocked.BlockedReason);
        Assert.Equal(blocked.UpdatedAt, blocked.StatusChangedAt);
        Assert.Equal("login API missing", (await t.Core.Tasks.GetAsync(t["tl"], task.Number)).BlockedReason);
        Assert.Equal("login API missing", Assert.Single(await t.Core.Tasks.ListAsync(t["tl"])).BlockedReason);

        // Still blocked after a reassignment: the reason of the transition into blocked stays.
        Assert.Equal("login API missing", (await t.Core.Tasks.AssignAsync(t["tl"], task.Number, "tester")).BlockedReason);

        var unblocked = await MoveAsync(t, "tester", task.Number, TaskState.Doing, "API is there now");
        Assert.Null(unblocked.BlockedReason);
        Assert.Null(Assert.Single(await t.Core.Tasks.ListAsync(t["tl"])).BlockedReason);
    }
}
