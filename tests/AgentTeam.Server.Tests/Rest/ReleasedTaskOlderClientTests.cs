using System.Net.Http.Json;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>Clients released before protocol 2.1 do not know releasedAt: they see a task in done (docs/protocol/v2.md).</summary>
public class ReleasedTaskOlderClientTests
{
    /// <summary>The task states and the part of the task type that a 2.0 client reads.</summary>
    private enum State20 { Todo, Doing, Review, Done, Blocked }

    private sealed record Task20(string Number, State20 Status);

    private sealed record View20(List<Task20> Tasks);

    private static async Task<(HttpClient Human, string ProjectId)> StartWithReleasedTaskAsync(TestApp app)
    {
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        (await human.PostJsonAsync(Api.P(Routes.Tasks, pid), new CreateTaskRequest { Title = "Login" })).EnsureSuccessStatusCode();
        foreach (var to in new[] { TaskState.Doing, TaskState.Review, TaskState.Done })
        {
            (await MoveAsync(human, pid, to)).EnsureSuccessStatusCode();
        }
        await app.App.Services.GetRequiredService<ITeamStore>().MarkReleasedAsync(pid, 1, DateTimeOffset.UtcNow);
        return (human, pid);
    }

    private static Task<HttpResponseMessage> MoveAsync(HttpClient client, string projectId, TaskState to) =>
        client.PostJsonAsync(Api.P(Routes.TaskStatus, projectId, ("taskId", "T-1")), new UpdateTaskStatusRequest { Status = to });

    private static async Task<T> GetAsync<T>(HttpClient client, string projectId, string route) =>
        (await client.GetFromJsonAsync<T>(Api.P(route, projectId, ("taskId", "T-1")), TeamJson.Options))!;

    [Fact]
    public async Task A_released_task_is_a_done_task_for_an_older_client()
    {
        await using var app = await TestApp.StartAsync();
        var (client, pid) = await StartWithReleasedTaskAsync(app);

        // The answer does carry the field the older client must ignore.
        Assert.Contains("\"releasedAt\":", await client.GetStringAsync(Api.P(Routes.Task, pid, ("taskId", "T-1"))));
        var expected = new Task20("T-1", State20.Done);
        Assert.Equal(expected, await GetAsync<Task20>(client, pid, Routes.Task));
        Assert.Equal([expected], await GetAsync<List<Task20>>(client, pid, Routes.Tasks));
        Assert.Equal([expected], (await GetAsync<View20>(client, pid, Routes.BoardView)).Tasks);
    }

    [Fact]
    public async Task An_older_client_reopens_a_released_task_and_the_mark_is_gone()
    {
        await using var app = await TestApp.StartAsync();
        var (client, pid) = await StartWithReleasedTaskAsync(app);

        var reopened = await (await MoveAsync(client, pid, TaskState.Todo)).ReadAsync<Task20>();

        Assert.Equal(State20.Todo, reopened.Status);
        Assert.DoesNotContain("releasedAt", await client.GetStringAsync(Api.P(Routes.Task, pid, ("taskId", "T-1"))));
    }
}
