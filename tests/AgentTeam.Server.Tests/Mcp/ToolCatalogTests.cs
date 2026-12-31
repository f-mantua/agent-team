using AgentTeam.Contracts;
using ModelContextProtocol.Client;

namespace AgentTeam.Server.Tests.Mcp;

public class ToolCatalogTests
{
    /// <summary>All tools: expected and required parameters (contracts/mcp-tools.md).</summary>
    public static TheoryData<string, string[], string[]> AllTools => new()
    {
        { McpToolNames.GetUsage, [], [] },
        { McpToolNames.Join, ["name", "role", "cliKind", "team", "invitation"], ["name", "role"] },
        { McpToolNames.RenewSession, [], [] },
        { McpToolNames.WhoAmI, [], [] },
        { McpToolNames.ListMembers, ["team"], [] },
        { McpToolNames.SetStatus, ["status"], ["status"] },
        { McpToolNames.SendMessage, ["to", "type", "body", "thread", "replyTo", "priority", "refs", "idempotencyKey", "noWake"], ["to", "type", "body"] },
        { McpToolNames.ReadInbox, ["unackedOnly", "limit", "ack"], [] },
        { McpToolNames.AckMessages, ["ids"], ["ids"] },
        { McpToolNames.WaitForMessages, ["timeoutSeconds"], [] },
        { McpToolNames.GetThread, ["thread", "replyTo"], ["thread"] },
        { McpToolNames.Ask, ["to", "body", "thread", "timeoutSeconds"], ["to", "body"] },
        { McpToolNames.Answer, ["questionId", "body"], ["questionId", "body"] },
        { McpToolNames.ListTasks, ["status", "assignee", "mine"], [] },
        { McpToolNames.GetTask, ["id"], ["id"] },
        { McpToolNames.CreateTask, ["title", "description", "assignee", "team", "dependsOn", "refs"], ["title"] },
        { McpToolNames.ClaimTask, ["id"], ["id"] },
        { McpToolNames.AssignTask, ["id", "assignee"], ["id", "assignee"] },
        { McpToolNames.UpdateTaskStatus, ["id", "status", "reason"], ["id", "status"] },
        { McpToolNames.PublishContract, ["name", "content", "summary", "description"], ["name", "content"] },
        { McpToolNames.GetContract, ["name", "version"], ["name"] },
        { McpToolNames.ListContracts, [], [] },
        { McpToolNames.SubscribeContract, ["name"], ["name"] },
        { McpToolNames.ReserveFiles, ["patterns", "reason", "ttlMinutes"], ["patterns"] },
        { McpToolNames.ReleaseFiles, ["reservationId"], ["reservationId"] },
        { McpToolNames.ListReservations, [], [] },
        { McpToolNames.AddComment, ["task", "body"], ["task", "body"] },
        { McpToolNames.ListComments, ["task"], ["task"] },
        { McpToolNames.ListPermissions, ["open"], [] },
        { McpToolNames.AnswerPermission, ["permissionId", "verdict", "reason"], ["permissionId", "verdict", "reason"] },
        { McpToolNames.LinkPullRequest, ["url", "tasks"], ["url", "tasks"] },
        { McpToolNames.UnlinkPullRequest, ["url", "tasks"], ["url", "tasks"] },
        { McpToolNames.ListPullRequests, [], [] },
        { McpToolNames.ReleaseTasks, ["tasks"], ["tasks"] },
    };

    [Fact]
    public async Task Tools_list_is_exactly_the_catalog_of_McpToolNames()
    {
        var (app, _, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;

        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(McpToolNames.All.Order(), tools.Select(t => t.Name).Order());
        Assert.Equal(McpToolNames.All.Order(), AllTools.Select(row => row.Data.Item1).Order());
    }

    private static async Task<(TestApp App, string Pid, McpClient Client)> SetupAsync()
    {
        var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        return (app, pid, await app.ConnectMcpAsync(pid));
    }

    [Theory]
    [MemberData(nameof(AllTools))]
    public async Task Tools_list_has_tool_with_description_and_parameter_schema(string name, string[] parameters, string[] required)
    {
        var (app, _, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;

        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var tool = Assert.Single(tools, t => t.Name == name);
        Assert.False(string.IsNullOrWhiteSpace(tool.Description));
        Assert.True(tool.Description.Length > 40, $"Description too thin for {name}: {tool.Description}");

        var schema = tool.JsonSchema;
        var props = schema.TryGetProperty("properties", out var p) ? p.EnumerateObject().Select(x => x.Name).ToHashSet() : [];
        Assert.Equal(parameters.ToHashSet(), props);
        foreach (var prop in parameters)
        {
            Assert.True(p.GetProperty(prop).TryGetProperty("description", out var d) && d.GetString()!.Length > 0,
                $"{name}.{prop} has no description");
        }
        var req = schema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(x => x.GetString()!).ToHashSet() : [];
        Assert.Equal(required.ToHashSet(), req);
    }

    [Fact]
    public async Task Enum_parameters_list_their_values_in_camel_case()
    {
        var (app, _, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;

        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var send = tools.Single(t => t.Name == McpToolNames.SendMessage).JsonSchema.GetRawText();
        Assert.Contains("\"handoff\"", send, StringComparison.Ordinal);
        Assert.Contains("\"urgent\"", send, StringComparison.Ordinal);
        var status = tools.Single(t => t.Name == McpToolNames.SetStatus).JsonSchema.GetRawText();
        Assert.Contains("\"busy\"", status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tool_descriptions_carry_the_team_rules()
    {
        var (app, _, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;

        var tools = (await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).ToDictionary(t => t.Name);
        var send = tools[McpToolNames.SendMessage].Description;
        Assert.Contains("push", send, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("branch", send, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("@all", send, StringComparison.Ordinal);
        Assert.Contains("lead", send, StringComparison.Ordinal);
        var wait = tools[McpToolNames.WaitForMessages].Description;
        Assert.Contains("team --as <name> wait", wait, StringComparison.Ordinal);
        Assert.Contains("background", wait, StringComparison.Ordinal);
        Assert.Contains("blocks", wait, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("join", tools[McpToolNames.Join].Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("already_answered when the human has already answered in your place", tools[McpToolNames.Answer].Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("type", "nope")]
    [InlineData("priority", "asap")]
    public async Task Invalid_enum_parameter_is_validation_error_and_nothing_is_saved(string field, string value)
    {
        var (app, pid, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");
        await client.JoinMcpAsync("dev-1");

        var args = new Dictionary<string, object?> { ["to"] = new[] { "tester" }, ["type"] = "info", ["body"] = "x", [field] = value };
        var result = await client.CallToolAsync(McpToolNames.SendMessage, args, cancellationToken: TestContext.Current.CancellationToken);

        var error = result.Error(ErrorCodes.ValidationError);
        Assert.Equal(field, error.Details!["field"]!.GetValue<string>());
        Assert.Contains($"'{value}'", error.Message, StringComparison.Ordinal);
        Assert.Contains("Allowed values", error.Message, StringComparison.Ordinal);
        var inbox = await tester.GetStringAsync(Api.P(Routes.Inbox, pid), TestContext.Current.CancellationToken);
        Assert.Equal("[]", inbox);
    }

    [Fact]
    public async Task Missing_required_parameter_is_validation_error()
    {
        var (app, _, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;
        await client.JoinMcpAsync("dev-1");

        var error = (await client.CallAsync(McpToolNames.GetThread)).Error(ErrorCodes.ValidationError);
        Assert.Equal("thread", error.Details!["field"]!.GetValue<string>());
    }

    [Fact]
    public async Task Server_instructions_summarize_team_rules()
    {
        var (app, _, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;

        var text = client.ServerInstructions;
        Assert.NotNull(text);
        foreach (var expected in new[] { "join", "send_message", "read_inbox", "directive", "team --as <name> wait --until-message", "background", "never end", "wait_for_messages", "push", "branch", "@all", "lead", "human", "comment", "list_comments", "add_comment" })
        {
            Assert.Contains(expected, text, StringComparison.OrdinalIgnoreCase);
        }
        // T-15: the wait never times out, so no exit 10 to handle.
        Assert.DoesNotContain("--timeout 600", text, StringComparison.Ordinal);
        Assert.DoesNotContain("10 = timeout", text, StringComparison.Ordinal);
        // pr-t15 review 1: a wait ended by the CLI is restarted; only an error printed by team goes to the human.
        Assert.Contains("without an error printed by `team`", text, StringComparison.Ordinal);
        Assert.Contains("just start it again", text, StringComparison.Ordinal);
        Assert.DoesNotContain("any other exit is a real problem", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wait_for_messages_points_to_the_wait_with_no_timeout()
    {
        var (app, _, client) = await SetupAsync();
        await using var _ = app;
        await using var __ = client;

        var tool = (await client.ListToolsAsync()).Single(t => t.Name == McpToolNames.WaitForMessages);

        Assert.Contains("team --as <name> wait --until-message", tool.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("--timeout 600", tool.Description, StringComparison.Ordinal);
        Assert.Contains("start it again", tool.Description, StringComparison.Ordinal);
    }
}
