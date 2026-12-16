using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using ModelContextProtocol.Client;

namespace AgentTeam.Server.Tests.Mcp;

public class MessagingToolsTests
{
    private static async Task<(TestApp App, string Pid)> SetupAsync()
    {
        var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        return (app, pid);
    }

    private static object Handoff(string to = "tester", string? key = null) => new
    {
        to = new[] { to },
        type = "handoff",
        body = "Login ready",
        thread = "login",
        refs = new[] { new { kind = "branch", value = "feat/login", pushed = true } },
        idempotencyKey = key,
    };

    [Fact]
    public async Task Join_binds_session_to_agent_and_whoami_returns_it()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        await using var mcp = await app.ConnectMcpAsync(pid);

        var join = await mcp.JoinMcpAsync("Dev-1");
        Assert.Equal("dev-1@default", join.Agent.Address);
        Assert.False(join.Resumed);
        Assert.False(string.IsNullOrEmpty(join.Token));

        var me = (await mcp.CallAsync(McpToolNames.WhoAmI)).Ok<AgentDto>();
        Assert.Equal("dev-1", me.Name);
        Assert.Equal("dev", me.Role);
        Assert.Equal(CliKind.Claude, me.CliKind);

        // The returned token is the same one usable over REST.
        var rest = await app.ClientWithToken(join.Token).GetFromJsonAsync<AgentDto>(Api.P(Routes.Me, pid), TeamJson.Options);
        Assert.Equal("dev-1", rest!.Name);
    }

    [Theory]
    [InlineData(McpToolNames.WhoAmI)]
    [InlineData(McpToolNames.ListMembers)]
    [InlineData(McpToolNames.SetStatus)]
    [InlineData(McpToolNames.SendMessage)]
    [InlineData(McpToolNames.ReadInbox)]
    [InlineData(McpToolNames.AckMessages)]
    [InlineData(McpToolNames.WaitForMessages)]
    [InlineData(McpToolNames.GetThread)]
    public async Task Tools_without_join_give_not_joined(string tool)
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        await using var mcp = await app.ConnectMcpAsync(pid);

        object? args = tool switch
        {
            McpToolNames.SetStatus => new { status = "busy" },
            McpToolNames.SendMessage => Handoff(),
            McpToolNames.AckMessages => new { ids = new[] { "x" } },
            McpToolNames.WaitForMessages => new { timeoutSeconds = 1 },
            McpToolNames.GetThread => new { thread = "login" },
            _ => null,
        };
        var error = (await mcp.CallAsync(tool, args)).Error(ErrorCodes.NotJoined);
        Assert.Contains("join", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task List_members_and_set_status()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        await app.JoinAsync(pid, "tester", role: "tester");
        await using var mcp = await app.ConnectMcpAsync(pid);
        var join = await mcp.JoinMcpAsync("dev-1");

        var members = (await mcp.CallAsync(McpToolNames.ListMembers)).Ok<List<AgentDto>>();
        Assert.Contains(members, m => m.Name == "dev-1");
        Assert.Contains(members, m => m.Name == "tester");
        Assert.Empty((await mcp.CallAsync(McpToolNames.ListMembers, new { team = "other" })).Ok<List<AgentDto>>());

        var busy = (await mcp.CallAsync(McpToolNames.SetStatus, new { status = "busy" })).Ok<AgentDto>();
        Assert.Equal(AgentStatus.Busy, busy.Status);
        var rest = await app.ClientWithToken(join.Token).GetFromJsonAsync<AgentDto>(Api.P(Routes.Me, pid), TeamJson.Options);
        Assert.Equal(AgentStatus.Busy, rest!.Status);

        (await mcp.CallAsync(McpToolNames.SetStatus, new { status = "offline" })).Error(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Send_read_inbox_ack_and_thread()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        await using var dev = await app.ConnectMcpAsync(pid);
        await using var tester = await app.ConnectMcpAsync(pid);
        await dev.JoinMcpAsync("dev-1");
        await tester.JoinMcpAsync("tester", role: "tester");

        var sent = (await dev.CallAsync(McpToolNames.SendMessage, Handoff(key: "k1"))).Ok<MessageDto>();
        Assert.Equal("dev-1@default", sent.From);
        Assert.Equal(["tester@default"], sent.Recipients);
        Assert.Equal(MessageType.Handoff, sent.Type);
        Assert.True(Assert.Single(sent.Refs).Pushed);
        var again = (await dev.CallAsync(McpToolNames.SendMessage, Handoff(key: "k1"))).Ok<MessageDto>();
        Assert.Equal(sent.Id, again.Id);

        var inbox = (await tester.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>();
        Assert.Equal(sent.Id, Assert.Single(inbox).Id);
        Assert.NotNull(inbox[0].Receipt!.DeliveredAt);

        var acked = (await tester.CallAsync(McpToolNames.AckMessages, new { ids = new[] { sent.Id } })).Ok<AckRequest>();
        Assert.Equal([sent.Id], acked.Ids);
        Assert.Empty((await tester.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());
        Assert.Single((await tester.CallAsync(McpToolNames.ReadInbox, new { unackedOnly = false, limit = 10 })).Ok<List<MessageDto>>());

        var thread = (await dev.CallAsync(McpToolNames.GetThread, new { thread = "login" })).Ok<List<MessageDto>>();
        Assert.Equal(sent.Id, Assert.Single(thread).Id);

        // Server 0.3 (T-14): replyTo narrows the thread to the replies of one message.
        var question = (await dev.CallAsync(McpToolNames.SendMessage, new { to = new[] { "tester" }, type = "question", body = "which db?", thread = "login" })).Ok<MessageDto>();
        var answer = (await tester.CallAsync(McpToolNames.SendMessage, new { to = new[] { "dev-1" }, type = "answer", body = "sqlite", thread = "login", replyTo = question.Id })).Ok<MessageDto>();
        var replies = (await dev.CallAsync(McpToolNames.GetThread, new { thread = "login", replyTo = question.Id })).Ok<List<MessageDto>>();
        Assert.Equal(answer.Id, Assert.Single(replies).Id);
        Assert.Equal(3, (await dev.CallAsync(McpToolNames.GetThread, new { thread = "login" })).Ok<List<MessageDto>>().Count);
    }

    [Fact]
    public async Task Send_to_unknown_recipient_is_recipient_not_found()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        await using var dev = await app.ConnectMcpAsync(pid);
        await dev.JoinMcpAsync("dev-1");

        var error = (await dev.CallAsync(McpToolNames.SendMessage, Handoff(to: "ghost"))).Error(ErrorCodes.RecipientNotFound);
        Assert.NotNull(error.Details);
    }

    [Fact]
    public async Task Wait_wakes_up_on_message_sent_via_rest()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        var (devRest, _) = await app.JoinAsync(pid, "dev-1");
        await using var tester = await app.ConnectMcpAsync(pid);
        await tester.JoinMcpAsync("tester", role: "tester");

        var wait = tester.CallAsync(McpToolNames.WaitForMessages, new { timeoutSeconds = 30 });
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(wait.IsCompleted);
        var sw = Stopwatch.StartNew();
        (await devRest.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["tester"], Type = MessageType.Info, Body = "hello",
        })).EnsureSuccessStatusCode();

        var messages = (await wait.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)).Ok<List<MessageDto>>();
        // Woken by the send, not by the 30 s timeout (T-20: 5 s separates the two on a slow CI runner; the SC-001 p95 budget
        // is measured in E2E LoadTests).
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"SC-001: woken after {sw.Elapsed} (timeout 30 s)");
        Assert.Equal("hello", Assert.Single(messages).Body);
        // Waiting does not acknowledge: the message stays in the inbox.
        Assert.Single((await tester.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());
    }

    [Fact]
    public async Task Wait_wakes_up_on_message_sent_from_another_mcp_session()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        await using var dev = await app.ConnectMcpAsync(pid);
        await using var tester = await app.ConnectMcpAsync(pid);
        await dev.JoinMcpAsync("dev-1");
        await tester.JoinMcpAsync("tester", role: "tester");

        var wait = tester.CallAsync(McpToolNames.WaitForMessages, new { timeoutSeconds = 30 });
        await Task.Delay(200, TestContext.Current.CancellationToken);
        (await dev.CallAsync(McpToolNames.SendMessage, Handoff())).Ok<MessageDto>();

        var messages = (await wait.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Ok<List<MessageDto>>();
        Assert.Equal(MessageType.Handoff, Assert.Single(messages).Type);
    }

    [Fact]
    public async Task Wait_times_out_with_empty_list_and_validates_range()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        await using var tester = await app.ConnectMcpAsync(pid);
        await tester.JoinMcpAsync("tester", role: "tester");

        var sw = Stopwatch.StartNew();
        var result = await tester.CallAsync(McpToolNames.WaitForMessages, new { timeoutSeconds = 1 });
        Assert.Empty(result.Ok<List<MessageDto>>());
        // Lasts the 1 s asked for: not an immediate return, and well short of the 60 s maximum (T-20: upper bound 10 s).
        Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));

        (await tester.CallAsync(McpToolNames.WaitForMessages, new { timeoutSeconds = 0 })).Error(ErrorCodes.ValidationError);
        (await tester.CallAsync(McpToolNames.WaitForMessages, new { timeoutSeconds = 61 })).Error(ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Rejoin_with_same_name_resumes_and_keeps_inbox()
    {
        var (app, pid) = await SetupAsync();
        await using var _ = app;
        var (devRest, _) = await app.JoinAsync(pid, "dev-1");
        await using (var first = await app.ConnectMcpAsync(pid))
        {
            await first.JoinMcpAsync("tester", role: "tester");
        }
        (await devRest.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["tester"], Type = MessageType.Info, Body = "while you were away",
        })).EnsureSuccessStatusCode();

        await using McpClient second = await app.ConnectMcpAsync(pid);
        var join = await second.JoinMcpAsync("tester", role: "tester");
        Assert.True(join.Resumed);
        Assert.Single((await second.CallAsync(McpToolNames.ReadInbox)).Ok<List<MessageDto>>());
    }
}
