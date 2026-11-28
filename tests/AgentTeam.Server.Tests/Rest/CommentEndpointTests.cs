using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>POST/GET tasks/{id}/comments (specs/002-web-board/contracts/rest-api.md).</summary>
public class CommentEndpointTests
{
    private static async Task<(TestApp App, string Pid, HttpClient Human, HttpClient Dev)> SetupAsync()
    {
        var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        (await human.PostJsonAsync(Api.P(Routes.Tasks, pid), new CreateTaskRequest { Title = "Login", Assignee = "dev-1" }))
            .EnsureSuccessStatusCode();
        return (app, pid, human, dev);
    }

    [Fact]
    public async Task Add_returns_201_with_the_comment_and_its_recipients()
    {
        var (app, pid, human, dev) = await SetupAsync();
        await using var _ = app;

        var res = await human.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), new AddCommentRequest { Body = "cover <b>empty</b> ISBN" });

        Assert.Equal(201, (int)res.StatusCode);
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        Assert.Equal(["id", "taskId", "taskNumber", "author", "body", "messageId", "recipients", "createdAt"],
            json.Select(p => p.Key));
        Assert.Equal("T-1", json["taskNumber"]!.GetValue<string>());
        Assert.Equal("human", json["author"]!.GetValue<string>());
        Assert.Equal("cover <b>empty</b> ISBN", json["body"]!.GetValue<string>());
        Assert.Equal("dev-1@default", Assert.Single(json["recipients"]!.AsArray())!.GetValue<string>());

        var inbox = await (await dev.GetAsync(Api.P(Routes.Inbox, pid), TestContext.Current.CancellationToken)).ReadAsync<List<MessageDto>>();
        var msg = inbox.Single(m => m.Type == MessageType.Comment);
        Assert.Equal(json["messageId"]!.GetValue<string>(), msg.Id);
        Assert.Equal("task-T-1", msg.Thread);
    }

    [Fact]
    public async Task List_is_chronological_for_any_member_by_number_or_id()
    {
        var (app, pid, human, dev) = await SetupAsync();
        await using var _ = app;
        var task = await (await human.GetAsync(Api.P(Routes.Task, pid, ("taskId", "T-1")), TestContext.Current.CancellationToken)).ReadAsync<TaskDto>();
        (await human.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), new AddCommentRequest { Body = "first" })).EnsureSuccessStatusCode();
        (await dev.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", task.Id)), new AddCommentRequest { Body = "second" })).EnsureSuccessStatusCode();

        var byNumber = await (await dev.GetAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), TestContext.Current.CancellationToken))
            .ReadAsync<List<TaskCommentDto>>();
        var byId = await (await human.GetAsync(Api.P(Routes.TaskComments, pid, ("taskId", task.Id)), TestContext.Current.CancellationToken))
            .ReadAsync<List<TaskCommentDto>>();

        Assert.Equal(["first", "second"], byNumber.Select(c => c.Body));
        Assert.Equal(["human", "dev-1"], byNumber.Select(c => c.Author));
        Assert.Equal(["human"], byNumber[1].Recipients);
        Assert.Equal(byNumber.Select(c => c.Id), byId.Select(c => c.Id));
    }

    [Fact]
    public async Task Errors_unknown_task_empty_and_too_large()
    {
        var (app, pid, human, _) = await SetupAsync();
        await using var __ = app;

        await HttpAssert.ErrorAsync(await human.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-9")), new AddCommentRequest { Body = "x" }),
            404, ErrorCodes.TaskNotFound);
        await HttpAssert.ErrorAsync(await human.GetAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-9")), TestContext.Current.CancellationToken),
            404, ErrorCodes.TaskNotFound);
        await HttpAssert.ErrorAsync(await human.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), new AddCommentRequest { Body = "  " }),
            400, ErrorCodes.ValidationError);
        await HttpAssert.ErrorAsync(await human.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")),
            new AddCommentRequest { Body = new string('x', 64 * 1024 + 1) }), 413, ErrorCodes.MessageTooLarge);
        await HttpAssert.ErrorAsync(await human.PostAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")),
            new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken), 400, ErrorCodes.ValidationError);

        var list = await (await human.GetAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), TestContext.Current.CancellationToken))
            .ReadAsync<List<TaskCommentDto>>();
        Assert.Empty(list);
    }

    [Fact]
    public async Task Without_a_token_it_is_unauthorized()
    {
        var (app, pid, _, _) = await SetupAsync();
        await using var __ = app;

        await HttpAssert.ErrorAsync(await app.Client.GetAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), TestContext.Current.CancellationToken),
            401, ErrorCodes.Unauthorized);
    }
}
