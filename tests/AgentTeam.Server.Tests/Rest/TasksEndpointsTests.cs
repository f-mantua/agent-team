using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class TasksEndpointsTests
{
    [Fact]
    public async Task Task_board_over_rest()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");

        var created = await human.PostJsonAsync(Api.P(Routes.Tasks, pid), new CreateTaskRequest { Title = "Login", ExternalId = "42" });
        Assert.Equal(201, (int)created.StatusCode);
        var task = await created.ReadAsync<TaskDto>();
        Assert.Equal("T-1", task.Number);

        var claim = await dev.PostJsonAsync(Api.P(Routes.TaskClaim, pid, ("taskId", "T-1")), new ClaimTaskRequest());
        Assert.Equal("dev-1", (await claim.ReadAsync<TaskDto>()).Assignee);
        var lost = await tester.PostJsonAsync(Api.P(Routes.TaskClaim, pid, ("taskId", "T-1")), new ClaimTaskRequest());
        await HttpAssert.ErrorAsync(lost, 409, ErrorCodes.TaskAlreadyClaimed);

        var blocked = await dev.PostJsonAsync(Api.P(Routes.TaskStatus, pid, ("taskId", task.Id)), new UpdateTaskStatusRequest { Status = TaskState.Blocked });
        await HttpAssert.ErrorAsync(blocked, 400, ErrorCodes.ValidationError);
        var invalid = await dev.PostJsonAsync(Api.P(Routes.TaskStatus, pid, ("taskId", task.Id)), new UpdateTaskStatusRequest { Status = TaskState.Done });
        await HttpAssert.ErrorAsync(invalid, 409, ErrorCodes.InvalidTransition);
        var review = await dev.PostJsonAsync(Api.P(Routes.TaskStatus, pid, ("taskId", task.Id)), new UpdateTaskStatusRequest { Status = TaskState.Review });
        Assert.Equal(TaskState.Review, (await review.ReadAsync<TaskDto>()).Status);

        var assigned = await human.PostJsonAsync(Api.P(Routes.TaskAssign, pid, ("taskId", "T-1")), new AssignTaskRequest("tester"));
        Assert.Equal("tester", (await assigned.ReadAsync<TaskDto>()).Assignee);

        var mine = await tester.GetFromJsonAsync<List<TaskDto>>(Api.P(Routes.Tasks, pid) + "?mine=true", TeamJson.Options);
        Assert.Equal("T-1", Assert.Single(mine!).Number);
        var byStatus = await human.GetFromJsonAsync<List<TaskDto>>(Api.P(Routes.Tasks, pid) + "?status=review", TeamJson.Options);
        Assert.Single(byStatus!);
        var shown = await human.GetFromJsonAsync<TaskDto>(Api.P(Routes.Task, pid, ("taskId", "T-1")), TeamJson.Options);
        Assert.Equal(4, shown!.History!.Count);
        await HttpAssert.ErrorAsync(await human.GetAsync(Api.P(Routes.Task, pid, ("taskId", "T-9"))), 404, ErrorCodes.TaskNotFound);
    }
}
