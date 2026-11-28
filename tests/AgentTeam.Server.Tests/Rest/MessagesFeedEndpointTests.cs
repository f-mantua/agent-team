using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>GET messages, the human's feed (specs/002-web-board/contracts/rest-api.md, data-model.md "Feed query").</summary>
public class MessagesFeedEndpointTests
{
    private static async Task<(TestApp App, string Pid, HttpClient Human, HttpClient Dev, HttpClient Tester)> SetupAsync()
    {
        var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");
        return (app, pid, app.ClientWithToken(init.HumanToken), dev, tester);
    }

    private static async Task SendAsync(HttpClient from, string pid, string to, string body, MessageType type = MessageType.Info,
        string? thread = null, string? taskRef = null) =>
        (await from.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = [to],
            Type = type,
            Body = body,
            Thread = thread,
            Refs = taskRef is null ? null : [new RefDto { Kind = RefKind.Task, Value = taskRef }],
        })).EnsureSuccessStatusCode();

    private static async Task<List<MessageDto>> FeedAsync(HttpClient human, string pid, string query = "") =>
        await (await human.GetAsync(Api.P(Routes.MessagesFeed, pid) + query, TestContext.Current.CancellationToken)).ReadAsync<List<MessageDto>>();

    [Fact]
    public async Task Feed_is_newest_first_and_filters_by_agent_thread_type_and_task()
    {
        var (app, pid, human, dev, tester) = await SetupAsync();
        await using var _ = app;
        (await human.PostJsonAsync(Api.P(Routes.Tasks, pid), new CreateTaskRequest { Title = "Login" })).EnsureSuccessStatusCode();
        await SendAsync(dev, pid, "tester", "handoff", MessageType.Handoff, "login", taskRef: "T-1");
        await SendAsync(tester, pid, "dev-1", "bug", MessageType.Bug, "login");
        await SendAsync(human, pid, "dev-1", "directive", MessageType.Directive, "standup");
        (await human.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), new AddCommentRequest { Body = "comment" }))
            .EnsureSuccessStatusCode(); // nobody concerned: stored without a message

        Assert.Equal(["directive", "bug", "handoff"], (await FeedAsync(human, pid)).Select(m => m.Body));
        Assert.Equal(["bug", "handoff"], (await FeedAsync(human, pid, "?agent=tester")).Select(m => m.Body));
        Assert.Equal(["bug", "handoff"], (await FeedAsync(human, pid, "?thread=login")).Select(m => m.Body));
        Assert.Equal(["bug"], (await FeedAsync(human, pid, "?type=bug")).Select(m => m.Body));
        Assert.Equal(["handoff"], (await FeedAsync(human, pid, "?task=T-1")).Select(m => m.Body));
        Assert.Equal(["directive"], (await FeedAsync(human, pid, "?agent=dev-1&type=directive")).Select(m => m.Body));
        var newest = (await FeedAsync(human, pid))[0];
        Assert.Equal(["dev-1@default"], newest.Recipients);
        Assert.Equal(MessageType.Directive, newest.Type);
    }

    [Fact]
    public async Task Feed_pages_with_before_and_limit()
    {
        var (app, pid, human, dev, _) = await SetupAsync();
        await using var _ = app;
        for (var i = 1; i <= 5; i++)
        {
            await SendAsync(dev, pid, "tester", $"m{i}");
        }

        var page1 = await FeedAsync(human, pid, "?limit=2");
        var page2 = await FeedAsync(human, pid, $"?limit=2&before={page1[^1].Id}");
        var page3 = await FeedAsync(human, pid, $"?limit=2&before={page2[^1].Id}");

        Assert.Equal(["m5", "m4"], page1.Select(m => m.Body));
        Assert.Equal(["m3", "m2"], page2.Select(m => m.Body));
        Assert.Equal(["m1"], page3.Select(m => m.Body));
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=201")]
    [InlineData("?limit=abc")]
    [InlineData("?type=nope")]
    [InlineData("?thread=bad%20thread")]
    public async Task Invalid_query_is_validation_error(string query)
    {
        var (app, pid, human, _, _) = await SetupAsync();
        await using var _ = app;

        await HttpAssert.ErrorAsync(await human.GetAsync(Api.P(Routes.MessagesFeed, pid) + query, TestContext.Current.CancellationToken),
            400, ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Unknown_task_is_task_not_found()
    {
        var (app, pid, human, _, _) = await SetupAsync();
        await using var _ = app;

        await HttpAssert.ErrorAsync(await human.GetAsync(Api.P(Routes.MessagesFeed, pid) + "?task=T-9", TestContext.Current.CancellationToken),
            404, ErrorCodes.TaskNotFound);
    }

    [Fact]
    public async Task Agents_get_human_only_and_reading_changes_no_receipt()
    {
        var (app, pid, human, dev, tester) = await SetupAsync();
        await using var _ = app;
        await SendAsync(dev, pid, "tester", "ready");

        await HttpAssert.ErrorAsync(await dev.GetAsync(Api.P(Routes.MessagesFeed, pid), TestContext.Current.CancellationToken),
            403, ErrorCodes.HumanOnly);
        Assert.Single(await FeedAsync(human, pid));
        Assert.Single(await FeedAsync(human, pid, "?agent=tester"));

        // Still never delivered: the tester's wait returns it at once.
        var wait = await tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=1", TestContext.Current.CancellationToken);
        Assert.Equal(200, (int)wait.StatusCode);
        var fresh = await wait.ReadAsync<List<MessageDto>>();
        Assert.Equal("ready", Assert.Single(fresh).Body);
        Assert.Null(fresh[0].Receipt!.AckedAt);
    }
}
