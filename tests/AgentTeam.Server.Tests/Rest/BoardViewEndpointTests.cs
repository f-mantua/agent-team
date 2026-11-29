using System.Text.Json.Nodes;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>GET board/view (specs/002-web-board/contracts/rest-api.md, data-model.md BoardView).</summary>
public class BoardViewEndpointTests
{
    [Fact]
    public async Task Human_gets_the_board_view_in_camel_case()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        (await human.PostJsonAsync(Api.P(Routes.Tasks, pid), new CreateTaskRequest { Title = "Schema" })).EnsureSuccessStatusCode();
        (await human.PostJsonAsync(Api.P(Routes.Tasks, pid), new CreateTaskRequest { Title = "API", DependsOn = ["T-1"] })).EnsureSuccessStatusCode();
        (await dev.PostJsonAsync(Api.P(Routes.TaskClaim, pid, ("taskId", "T-1")), new ClaimTaskRequest())).EnsureSuccessStatusCode();
        (await dev.PostJsonAsync(Api.P(Routes.TaskStatus, pid, ("taskId", "T-1")),
            new UpdateTaskStatusRequest { Status = TaskState.Blocked, Reason = "DB down" })).EnsureSuccessStatusCode();

        var res = await human.GetAsync(Api.P(Routes.BoardView, pid), TestContext.Current.CancellationToken);

        Assert.Equal(200, (int)res.StatusCode);
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        Assert.Equal(pid, json["project"]!["id"]!.GetValue<string>());
        Assert.Equal("shop", json["project"]!["name"]!.GetValue<string>());
        Assert.NotNull(json["generatedAt"]);
        Assert.False(string.IsNullOrEmpty(json["lastEventId"]!.GetValue<string>()));
        var team = Assert.Single(json["teams"]!.AsArray())!;
        Assert.Equal("default", team["name"]!.GetValue<string>());

        var tasks = json["tasks"]!.AsArray();
        Assert.Equal(2, tasks.Count);
        var schema = tasks[0]!;
        Assert.Equal("T-1", schema["number"]!.GetValue<string>());
        Assert.Equal("blocked", schema["status"]!.GetValue<string>());
        Assert.Equal("dev-1", schema["assignee"]!.GetValue<string>());
        Assert.Equal("DB down", schema["blockedReason"]!.GetValue<string>());
        Assert.NotNull(schema["statusChangedAt"]);
        Assert.Empty(schema["openDependencies"]!.AsArray());
        Assert.Equal("T-1", Assert.Single(tasks[1]!["openDependencies"]!.AsArray())!.GetValue<string>());
        Assert.Equal(0, schema["commentCount"]!.GetValue<int>());
        var agent = Assert.Single(json["agents"]!.AsArray())!; // human excluded
        Assert.Equal("dev-1", agent["name"]!.GetValue<string>());
        Assert.Equal("dev-1@default", agent["address"]!.GetValue<string>());
        Assert.Equal("claude", agent["cliKind"]!.GetValue<string>());
        Assert.Empty(agent["currentTasks"]!.AsArray()); // T-1 is blocked, not doing
        Assert.Empty(agent["reservations"]!.AsArray());
        Assert.Equal(0, agent["unackedCount"]!.GetValue<int>());
        Assert.False(agent["needsAttention"]!.GetValue<bool>());
        Assert.Null(agent["attentionReason"]);

        (await human.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest { To = ["dev-1"], Type = MessageType.Info, Body = "hi" }))
            .EnsureSuccessStatusCode();
        var after = JsonNode.Parse(await human.GetStringAsync(Api.P(Routes.BoardView, pid), TestContext.Current.CancellationToken))!;
        var row = after["agents"]![0]!;
        Assert.Equal(1, row["unackedCount"]!.GetValue<int>());
        Assert.True(row["needsAttention"]!.GetValue<bool>());
        Assert.Equal("unread_not_waiting", row["attentionReason"]!.GetValue<string>());

        (await human.PostJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", "T-1")), new AddCommentRequest { Body = "why?" }))
            .EnsureSuccessStatusCode();
        var commented = JsonNode.Parse(await human.GetStringAsync(Api.P(Routes.BoardView, pid), TestContext.Current.CancellationToken))!;
        Assert.Equal(1, commented["tasks"]![0]!["commentCount"]!.GetValue<int>());
        Assert.Equal(0, commented["tasks"]![1]!["commentCount"]!.GetValue<int>());

        var typed = await (await human.GetAsync(Api.P(Routes.BoardView, pid), TestContext.Current.CancellationToken)).ReadAsync<BoardViewDto>();
        Assert.Equal(["T-1", "T-2"], typed.Tasks.Select(t => t.Number));
    }

    [Fact]
    public async Task Agents_get_human_only()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (lead, _) = await app.JoinAsync(pid, "tl", role: "lead");

        var res = await lead.GetAsync(Api.P(Routes.BoardView, pid), TestContext.Current.CancellationToken);

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.HumanOnly);
    }

    [Fact]
    public async Task Without_a_token_it_is_unauthorized()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;

        var res = await app.Client.GetAsync(Api.P(Routes.BoardView, pid), TestContext.Current.CancellationToken);

        await HttpAssert.ErrorAsync(res, 401, ErrorCodes.Unauthorized);
    }
}
