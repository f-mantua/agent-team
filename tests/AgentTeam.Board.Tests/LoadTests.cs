using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>
/// SC-007: with 500 tasks, 20 agents and 10,000 messages the page is ready (connection live, every column rendered
/// with all its cards, team panel and feed shown) in under 3 seconds. Tasks go through REST; messages and comments
/// are bulk-inserted in the store.
/// </summary>
public sealed class LoadTests(BoardFixture board, ITestOutputHelper output) : IClassFixture<BoardFixture>
{
    private static readonly TaskState[] Spread = [TaskState.Todo, TaskState.Doing, TaskState.Review, TaskState.Blocked, TaskState.Done];

    [Fact]
    public async Task Page_with_500_tasks_20_agents_and_10000_messages_is_ready_in_under_3_seconds()
    {
        board.RequireBrowser();
        var project = await board.SeedProjectAsync("load");
        var seed = new ProjectSeed(board, project);
        var agents = new Dictionary<string, string>();
        foreach (var name in Enumerable.Range(1, 20).Select(i => $"agent-{i}"))
        {
            agents[name] = await seed.JoinAsync(name);
        }
        var tasks = await SeedTasksAsync(project, agents, 500);
        await SeedMessagesAsync(project.Id, [.. agents.Keys], tasks, messages: 10_000, comments: 300);
        // SC-007 budget: ready in under 3 s, as the median of 3 loads after a warm-up one (T-20: first-load JIT, server
        // caches, browser start), so one slow load on a shared CI runner is noise while a page slow by design fails
        // every load. Each measured load is a first open: a new browser context (empty cache) on the warm server.
        // Each wait allows 10 s so a slow load is measured instead of failing the wait.
        await LoadAsync(await board.NewPageAsync(), project.AccessUrl);
        var loads = new List<TimeSpan>();
        for (var i = 0; i < 3; i++)
        {
            loads.Add(await LoadAsync(await board.NewPageAsync(), project.AccessUrl));
        }
        output.WriteLine($"Board page ready (500 tasks, 20 agents, 10,000 messages): {string.Join(", ", loads.Select(l => $"{l.TotalMilliseconds:F0} ms"))}");

        var median = loads.Order().ElementAt(loads.Count / 2);
        Assert.True(median < TimeSpan.FromSeconds(3),
            $"SC-007: page ready median {median.TotalMilliseconds:F0} ms; loads: {string.Join(", ", loads.Select(l => $"{l.TotalMilliseconds:F0} ms"))}");
    }

    /// <summary>Opens the board and waits until it is ready: live, every column with its 100 cards, team panel, feed.</summary>
    private static async Task<TimeSpan> LoadAsync(IPage page, string url)
    {
        const float Wait = 10_000;
        var start = Stopwatch.GetTimestamp();
        await page.GotoAsync(url);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live", new() { Timeout = Wait });
        foreach (var status in Spread)
        {
            var column = page.GetByTestId($"column-{status.ToString().ToLowerInvariant()}");
            await Expect(column.GetByTestId("column-count")).ToHaveTextAsync("100", new() { Timeout = Wait });
            await Expect(column.Locator("[data-testid^='card-T-']")).ToHaveCountAsync(100, new() { Timeout = Wait });
        }
        await Expect(page.Locator("[data-testid^='agent-agent-']")).ToHaveCountAsync(20, new() { Timeout = Wait });
        await Expect(page.GetByTestId("feed").Locator("[data-testid^='msg-']")).ToHaveCountAsync(50, new() { Timeout = Wait });
        var elapsed = Stopwatch.GetElapsedTime(start);
        await page.Context.CloseAsync(); // Release the stream before the next independent measurement.
        return elapsed;
    }

    /// <summary>Tasks over REST, assigned round-robin and spread evenly over the five statuses (moved by the assignee).</summary>
    private async Task<IReadOnlyList<TaskDto>> SeedTasksAsync(BoardProject project, Dictionary<string, string> agents, int count)
    {
        var names = agents.Keys.ToArray();
        var tasks = new TaskDto[count];
        await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, ct) =>
        {
            var target = Spread[i % Spread.Length];
            var assignee = target == TaskState.Todo ? null : names[i % names.Length];
            using var human = board.Http(project.HumanToken);
            var task = await PostAsync<TaskDto>(human, Routes.Fill(Routes.Tasks, ("projectId", project.Id)),
                new CreateTaskRequest { Title = $"Load task {i + 1}", Assignee = assignee }, ct);
            if (assignee is not null)
            {
                using var dev = board.Http(agents[assignee]);
                TaskState[] path = target switch
                {
                    TaskState.Doing => [TaskState.Doing],
                    TaskState.Review => [TaskState.Doing, TaskState.Review],
                    TaskState.Blocked => [TaskState.Blocked],
                    _ => [TaskState.Doing, TaskState.Review, TaskState.Done],
                };
                foreach (var status in path)
                {
                    task = await PostAsync<TaskDto>(dev, Routes.Fill(Routes.TaskStatus, ("projectId", project.Id), ("taskId", task.Id)),
                        new UpdateTaskStatusRequest { Status = status, Reason = status == TaskState.Blocked ? "waiting for review" : null }, ct);
                }
            }
            tasks[i] = task;
        });
        return tasks;
    }

    /// <summary>Messages between the agents (with receipts) and task comments, inserted in one store transaction.</summary>
    private Task SeedMessagesAsync(string projectId, string[] agents, IReadOnlyList<TaskDto> tasks, int messages, int comments)
    {
        var store = board.Services.GetRequiredService<ITeamStore>();
        var ids = new UlidGenerator(board.Time);
        var now = board.Time.GetUtcNow();
        var types = new[] { MessageType.Info, MessageType.Handoff, MessageType.Bug, MessageType.Question, MessageType.Status };
        return store.WriteAsync(async s =>
        {
            for (var i = 0; i < messages; i++)
            {
                var from = agents[i % agents.Length];
                var to = agents[(i + 1) % agents.Length];
                var task = tasks[i % tasks.Count];
                await s.Messages.InsertAsync(new Message(ids.NewId(), projectId, $"{from}@default", [to], [to], types[i % types.Length],
                    $"thread-{i % 50}", null, Priority.Normal, $"Load message {i + 1} about {task.Number}",
                    [new MessageRef(RefKind.Task, task.Number, null, null)], null, now));
            }
            for (var i = 0; i < comments; i++)
            {
                await s.Comments.InsertAsync(new TaskComment(projectId, ids.NewId(), tasks[i % tasks.Count].Id, agents[i % agents.Length],
                    $"Load comment {i + 1}", null, now));
            }
            return 0;
        });
    }

    private static async Task<T> PostAsync<T>(HttpClient http, string route, object body, CancellationToken ct)
    {
        using var res = await http.PostAsJsonAsync(route, body, TeamJson.Options, ct);
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"POST {route} → {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync(ct)}");
        }
        return (await res.Content.ReadFromJsonAsync<T>(TeamJson.Options, ct))!;
    }
}
