using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>pull-requests with /link, /unlink and /reports, and tasks/release (specs/011-task-pull-requests/contracts/pull-requests.md).</summary>
public class PullRequestEndpointTests
{
    private const string Url = "https://github.com/o/r/pull/51";

    /// <summary>A project with T-1 and T-2, and the member dev-1.</summary>
    private static async Task<(TestApp App, string Pid, HttpClient Human, HttpClient Dev)> SetupAsync()
    {
        var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var human = app.ClientWithToken(init.HumanToken);
        foreach (var title in new[] { "Login", "Logout" })
        {
            (await human.PostJsonAsync(Api.P(Routes.Tasks, init.Project.Id), new CreateTaskRequest { Title = title })).EnsureSuccessStatusCode();
        }
        var (dev, _) = await app.JoinAsync(init.Project.Id, "dev-1");
        return (app, init.Project.Id, human, dev);
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string route, string pid, string url, params string[] tasks) =>
        client.PostJsonAsync(Api.P(route, pid), new PullRequestLinkRequest { Url = url, Tasks = tasks });

    private static Task<HttpResponseMessage> ReleaseAsync(HttpClient client, string pid, params string[] tasks) =>
        client.PostJsonAsync(Api.P(Routes.TasksRelease, pid), new ReleaseTasksRequest { Tasks = tasks });

    private static async Task<JsonObject> JsonAsync(HttpResponseMessage res)
    {
        Assert.Equal(200, (int)res.StatusCode);
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
    }

    private static async Task<JsonObject> GetAsync(HttpClient client, string path) =>
        await JsonAsync(await client.GetAsync(path, TestContext.Current.CancellationToken));

    [Fact]
    public async Task Link_answers_the_pull_request_with_its_tasks()
    {
        var (app, pid, _, dev) = await SetupAsync();
        await using var _ = app;

        var json = await JsonAsync(await PostAsync(dev, Routes.PullRequestLink, pid, Url + "/files", "T-1", "T-2"));

        // What is not known yet is absent, not null.
        Assert.Equal(["id", "number", "repository", "state", "tasks", "url"], json.Select(p => p.Key).Order());
        Assert.Equal((Url, "o/r", 51, "unchecked"),
            ((string)json["url"]!, (string)json["repository"]!, (int)json["number"]!, (string)json["state"]!));
        Assert.Equal(["T-1 Login todo", "T-2 Logout todo"], json["tasks"]!.AsArray().Select(t => $"{t!["number"]} {t["title"]} {t["status"]}"));
    }

    [Fact]
    public async Task The_task_and_the_list_show_the_link_until_it_is_removed()
    {
        var (app, pid, human, dev) = await SetupAsync();
        await using var _ = app;
        var task = Api.P(Routes.Task, pid, ("taskId", "T-1"));
        (await PostAsync(dev, Routes.PullRequestLink, pid, Url, "T-1")).EnsureSuccessStatusCode();

        Assert.Equal(Url, (string)Assert.Single((await GetAsync(human, task))["pullRequests"]!.AsArray())!["url"]!);
        var list = await GetAsync(human, Api.P(Routes.PullRequests, pid));
        Assert.Equal(Url, (string)Assert.Single(list["pullRequests"]!.AsArray())!["url"]!);
        Assert.Equal((false, false), ((bool)list["check"]!["periodic"]!, (bool)list["check"]!["upToDate"]!));

        Assert.Empty((await JsonAsync(await PostAsync(human, Routes.PullRequestUnlink, pid, Url, "T-1")))["tasks"]!.AsArray());

        Assert.False((await GetAsync(human, task)).ContainsKey("pullRequests"));
        Assert.Empty((await GetAsync(human, Api.P(Routes.PullRequests, pid)))["pullRequests"]!.AsArray());
    }

    [Fact]
    public async Task Errors_have_their_code_and_change_nothing()
    {
        var (app, pid, _, dev) = await SetupAsync();
        await using var _ = app;

        foreach (var route in new[] { Routes.PullRequestLink, Routes.PullRequestUnlink })
        {
            await HttpAssert.ErrorAsync(await PostAsync(dev, route, pid, "http://github.com/o/r/pull/51", "T-1"), 400, ErrorCodes.ValidationError);
            await HttpAssert.ErrorAsync(await PostAsync(dev, route, pid, Url), 400, ErrorCodes.ValidationError);
            await HttpAssert.ErrorAsync(await dev.PostJsonAsync(Api.P(route, pid), new { url = Url }), 400, ErrorCodes.ValidationError);
        }
        await HttpAssert.ErrorAsync(await PostAsync(dev, Routes.PullRequestLink, pid, Url, "T-1", "T-9"), 404, ErrorCodes.TaskNotFound);

        Assert.Empty((await GetAsync(dev, Api.P(Routes.PullRequests, pid)))["pullRequests"]!.AsArray());
    }

    [Fact]
    public async Task The_21st_pull_request_of_a_task_is_a_conflict()
    {
        var (app, pid, _, dev) = await SetupAsync();
        await using var _ = app;
        for (var number = 1; number <= 20; number++)
        {
            (await PostAsync(dev, Routes.PullRequestLink, pid, $"https://github.com/o/r/pull/{number}", "T-1")).EnsureSuccessStatusCode();
        }

        await HttpAssert.ErrorAsync(await PostAsync(dev, Routes.PullRequestLink, pid, Url, "T-1"), 409, ErrorCodes.TooManyPullRequests);
    }

    [Fact]
    public async Task Any_member_releases_tasks_in_done()
    {
        var (app, pid, _, dev) = await SetupAsync();
        await using var _ = app;
        await HttpAssert.ErrorAsync(await ReleaseAsync(dev, pid, "T-1"), 409, ErrorCodes.InvalidTransition);
        await HttpAssert.ErrorAsync(await ReleaseAsync(dev, pid), 400, ErrorCodes.ValidationError);
        foreach (var status in new[] { TaskState.Doing, TaskState.Review, TaskState.Done })
        {
            (await dev.PostJsonAsync(Api.P(Routes.TaskStatus, pid, ("taskId", "T-1")), new UpdateTaskStatusRequest { Status = status })).EnsureSuccessStatusCode();
        }

        var res = await ReleaseAsync(dev, pid, "T-1");

        Assert.Equal(200, (int)res.StatusCode);
        Assert.NotNull(Assert.Single(await res.ReadAsync<List<TaskDto>>()).ReleasedAt);
    }

    private static Task<HttpResponseMessage> ReportAsync(HttpClient client, string pid, object report) =>
        client.PostJsonAsync(Api.P(Routes.PullRequestReports, pid), report);

    [Fact]
    public async Task A_report_answers_what_changed()
    {
        var (app, pid, _, dev) = await SetupAsync();
        await using var _ = app;
        var id = (string)(await JsonAsync(await PostAsync(dev, Routes.PullRequestLink, pid, Url, "T-1")))["id"]!;
        foreach (var status in new[] { TaskState.Doing, TaskState.Review })
        {
            (await dev.PostJsonAsync(Api.P(Routes.TaskStatus, pid, ("taskId", "T-1")), new UpdateTaskStatusRequest { Status = status })).EnsureSuccessStatusCode();
        }
        var merge = new { results = new[] { new { id, state = "merged", mergeCommit = new string('a', 40), mergedAt = "2026-12-30T13:39:17Z" } } };

        var first = await JsonAsync(await ReportAsync(dev, pid, merge));
        var second = await JsonAsync(await ReportAsync(dev, pid, merge));

        Assert.Equal("merged", (string)Assert.Single(first["pullRequests"]!.AsArray())!["state"]!);
        var released = Assert.Single(first["released"]!.AsArray())!;
        Assert.Equal(("T-1", "done", true), ((string)released["number"]!, (string)released["status"]!, released["releasedAt"] is not null));
        Assert.Empty(second["pullRequests"]!.AsArray());
        Assert.Empty(second["released"]!.AsArray());
    }

    [Fact]
    public async Task A_report_of_a_problem_is_in_the_list()
    {
        var (app, pid, _, dev) = await SetupAsync();
        await using var _ = app;

        await JsonAsync(await ReportAsync(dev, pid, new { problem = "signedOut" }));

        Assert.Equal("signedOut", (string)(await GetAsync(dev, Api.P(Routes.PullRequests, pid)))["check"]!["lastProblem"]!);
        // JSON lets any number through as an enum value.
        foreach (var wrong in new object[] { new { }, new { problem = "tired" }, new { problem = 99 },
            new { results = new[] { new { id = "a", state = "merged" } } }, new { results = new[] { new { id = "a", state = 99 } } } })
        {
            await HttpAssert.ErrorAsync(await ReportAsync(dev, pid, wrong), 400, ErrorCodes.ValidationError);
        }
    }

    [Fact]
    public async Task A_board_link_reads_the_list_and_changes_nothing()
    {
        var (app, pid, human, dev) = await SetupAsync();
        await using var _ = app;
        (await PostAsync(dev, Routes.PullRequestLink, pid, Url, "T-1")).EnsureSuccessStatusCode();
        var grant = await (await human.PostJsonAsync(Api.P(Routes.BoardAccess, pid), new { write = true, answer = true })).ReadAsync<BoardAccessDto>();
        using var reader = app.ClientWithToken(grant.Token);

        Assert.Single((await GetAsync(reader, Api.P(Routes.PullRequests, pid)))["pullRequests"]!.AsArray());
        foreach (var token in new[] { grant.Token, grant.WriteToken!, grant.AnswerToken! })
        {
            using var board = app.ClientWithToken(token);
            board.DefaultRequestHeaders.Add("Origin", "http://localhost");
            await HttpAssert.ErrorAsync(await PostAsync(board, Routes.PullRequestLink, pid, Url, "T-2"), 401, ErrorCodes.Unauthorized);
            await HttpAssert.ErrorAsync(await PostAsync(board, Routes.PullRequestUnlink, pid, Url, "T-1"), 401, ErrorCodes.Unauthorized);
            await HttpAssert.ErrorAsync(await ReleaseAsync(board, pid, "T-1"), 401, ErrorCodes.Unauthorized);
            await HttpAssert.ErrorAsync(await ReportAsync(board, pid, new { problem = "signedOut" }), 401, ErrorCodes.Unauthorized);
        }
        await HttpAssert.ErrorAsync(await app.Client.GetAsync(Api.P(Routes.PullRequests, pid), TestContext.Current.CancellationToken),
            401, ErrorCodes.Unauthorized);
    }
}
