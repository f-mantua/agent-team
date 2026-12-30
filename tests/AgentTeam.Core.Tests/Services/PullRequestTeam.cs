using AgentTeam.Contracts;
using AgentTeam.TestSupport;
using static AgentTeam.TestSupport.PullRequestStates;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Teams with tasks in a given state and pull requests linked to them.</summary>
internal static class PullRequestTeam
{
    /// <summary>T-1 moved to <paramref name="state"/>, linked to one pull request for each state given.</summary>
    public static async Task<Team1> TeamAsync(TaskState state, params PullRequestState[] pullRequests)
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"));
        await t.AddTaskAsync("dev-1", state);
        for (var i = 1; i <= pullRequests.Length; i++)
        {
            await t.LinkAsync(i, "T-1");
            await t.H.Store.SetPullRequestAsync(t.ProjectId, i, pullRequests[i - 1]);
        }
        return t;
    }

    /// <summary>Creates a task and moves it to <paramref name="state"/>.</summary>
    public static async Task AddTaskAsync(this Team1 t, string by, TaskState state)
    {
        var task = await t.Core.Tasks.CreateAsync(t[by], new CreateTaskRequest { Title = "Login" });
        await t.MoveAsync(by, task.Number, state switch
        {
            TaskState.Todo => [],
            TaskState.Blocked => [TaskState.Blocked],
            _ => [.. new[] { TaskState.Doing, TaskState.Review, TaskState.Done }.TakeWhile(s => s <= state)],
        });
    }

    public static async Task MoveAsync(this Team1 t, string by, string task, params TaskState[] path)
    {
        foreach (var to in path)
        {
            await t.Core.Tasks.UpdateStatusAsync(t[by], task, new UpdateTaskStatusRequest { Status = to, Reason = "because" });
        }
    }

    public static Task LinkAsync(this Team1 t, int pullRequest, params string[] tasks) =>
        t.Core.PullRequests.LinkAsync(t["dev-1"], new PullRequestLinkRequest { Url = UrlOf(pullRequest), Tasks = tasks });

    /// <summary>The kinds of all events, oldest first: a message or a second change would show here.</summary>
    public static async Task<IReadOnlyList<string>> EventKindsAsync(this Team1 t) =>
        [.. (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Select(e => e.Kind)];
}
