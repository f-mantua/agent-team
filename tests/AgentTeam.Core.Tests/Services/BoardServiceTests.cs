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
}
