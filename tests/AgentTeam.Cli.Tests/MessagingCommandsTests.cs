using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class MessagingCommandsTests
{
    [Fact]
    public async Task Join_saves_the_token_and_rejoin_resumes()
    {
        await using var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();

        var invitation = await h.RunAsync("invite", "dev-1", "--role", "dev");
        var first = await Cli.RunAsync(h.Environment() with { In = new StringReader(invitation.Out) },
            ["join", "dev-1", "--role", "dev", "--cli", "claude", "--invite-stdin"]);
        var again = (await h.RunAsync("join", "dev-1", "--role", "dev", "--cli", "claude", "--json")).Json<JoinResponse>();

        Assert.Equal(0, first.ExitCode);
        Assert.Contains("dev-1@default", first.Out);
        Assert.True(again.Resumed);
        Assert.Equal(CliKind.Claude, again.Agent.CliKind);
        Assert.Equal(again.Token, new CredentialStore(h.Dirs.DataDir).Get(pid, "dev-1"));
    }

    [Fact]
    public async Task Join_rejects_an_unknown_cli()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("join", "dev-1", "--role", "dev", "--cli", "vim");

        Assert.Equal(2, res.ExitCode);
        Assert.StartsWith("error[validation_error]", res.Error);
    }

    [Fact]
    public async Task Send_supports_all_options_and_idempotency_key()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");

        var sent = (await h.RunAsync("--as", "dev-1", "send", "tester", "Login ready", "--type", "handoff", "--thread", "login",
            "--priority", "high", "--ref", "branch:feat/login:pushed", "--ref", "commit:abc123", "--ref", "url:https://x.test/a:b",
            "--key", "k1", "--json")).Json<MessageDto>();
        var dup = (await h.RunAsync("--as", "dev-1", "send", "tester", "Login ready", "--type", "handoff", "--thread", "login",
            "--key", "k1", "--json")).Json<MessageDto>();
        var reply = (await h.RunAsync("--as", "tester", "send", "dev-1,human", "ok", "--reply-to", sent.Id, "--thread", "login",
            "--json")).Json<MessageDto>();

        Assert.Equal(MessageType.Handoff, sent.Type);
        Assert.Equal("login", sent.Thread);
        Assert.Equal(Priority.High, sent.Priority);
        Assert.Equal("dev-1@default", sent.From);
        Assert.Equal(["tester"], sent.To);
        Assert.Equal(
            [(RefKind.Branch, "feat/login", (bool?)true), (RefKind.Commit, "abc123", null), (RefKind.Url, "https://x.test/a:b", null)],
            sent.Refs.Select(r => (r.Kind, r.Value, r.Pushed)));
        Assert.Equal(sent.Id, dup.Id);
        Assert.Equal(sent.Id, reply.ReplyTo);
        Assert.Equal(MessageType.Info, reply.Type);
        Assert.Equal(["dev-1", "human"], reply.To);
    }

    [Fact]
    public async Task Send_human_output_and_validation_errors()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");

        var ok = await h.RunAsync("send", "dev-1", "hello");
        var badType = await h.RunAsync("send", "dev-1", "hello", "--type", "gossip");
        var badRef = await h.RunAsync("send", "dev-1", "hello", "--ref", "nope:x");
        var badPriority = await h.RunAsync("send", "dev-1", "hello", "--priority", "max");
        var unknown = await h.RunAsync("send", "ghost", "hello");

        Assert.Equal(0, ok.ExitCode);
        Assert.Contains("dev-1", ok.Out);
        Assert.Equal(2, badType.ExitCode);
        Assert.Contains("gossip", badType.Error);
        Assert.Equal(2, badRef.ExitCode);
        Assert.Equal(2, badPriority.ExitCode);
        Assert.Equal(4, unknown.ExitCode);
        Assert.StartsWith("error[recipient_not_found]", unknown.Error);
    }

    [Fact]
    public async Task Inbox_prints_the_documented_human_format_and_json()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");
        var empty = await h.RunAsync("--as", "tester", "inbox");
        var sent = (await h.RunAsync("--as", "dev-1", "send", "tester", "Login ready on feat/login", "--type", "handoff",
            "--thread", "login", "--ref", "branch:feat/login:pushed", "--ref", "commit:abc123", "--json")).Json<MessageDto>();

        var human = await h.RunAsync("--as", "tester", "inbox");
        var json = (await h.RunAsync("--as", "tester", "inbox", "--json")).Json<List<MessageDto>>();

        Assert.Equal(0, empty.ExitCode);
        Assert.Contains("No messages", empty.Out);
        Assert.Equal(0, human.ExitCode);
        Assert.Equal(
            $"[{sent.Id}] handoff  dev-1@default → tester  thread=login  priority=normal\n" +
            "    Login ready on feat/login\n" +
            "  refs: branch:feat/login (pushed) · commit:abc123\n",
            human.Out.ReplaceLineEndings("\n"));
        Assert.Equal([sent.Id], json.Select(m => m.Id));
    }

    [Fact]
    public async Task Ack_by_id_and_all_then_inbox_all_still_shows_them()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        var ids = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add((await h.RunAsync("send", "dev-1", $"m{i}", "--json")).Json<MessageDto>().Id);
        }

        var ackOne = await h.RunAsync("--as", "dev-1", "ack", ids[0]);
        var afterOne = (await h.RunAsync("--as", "dev-1", "inbox", "--json")).Json<List<MessageDto>>();
        var ackAll = await h.RunAsync("--as", "dev-1", "ack", "--all");
        var afterAll = (await h.RunAsync("--as", "dev-1", "inbox", "--json")).Json<List<MessageDto>>();
        var everything = (await h.RunAsync("--as", "dev-1", "inbox", "--all", "--limit", "2", "--json")).Json<List<MessageDto>>();
        var nothing = await h.RunAsync("--as", "dev-1", "ack");

        Assert.Equal(0, ackOne.ExitCode);
        Assert.Equal(ids[1..], afterOne.Select(m => m.Id));
        Assert.Equal(0, ackAll.ExitCode);
        Assert.Contains("2", ackAll.Out);
        Assert.Empty(afterAll);
        Assert.Equal(2, everything.Count);
        Assert.Equal(2, nothing.ExitCode);
    }

    [Fact]
    public async Task Thread_lists_messages_in_order()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");
        await h.RunAsync("--as", "dev-1", "send", "tester", "Login ready", "--type", "handoff", "--thread", "login");
        await h.RunAsync("--as", "tester", "send", "dev-1", "empty password", "--type", "bug", "--thread", "login");

        var json = (await h.RunAsync("--as", "dev-1", "thread", "login", "--json")).Json<List<MessageDto>>();
        var human = await h.RunAsync("--as", "dev-1", "thread", "login");

        Assert.Equal([MessageType.Handoff, MessageType.Bug], json.Select(m => m.Type));
        Assert.True(human.Out.IndexOf("Login ready", StringComparison.Ordinal) < human.Out.IndexOf("empty password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Members_busy_idle_and_leave()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        h.Variables["TEAM_AGENT"] = "dev-1";

        var busy = await h.RunAsync("busy");
        var afterBusy = (await h.RunAsync("members", "--json")).Json<List<AgentDto>>();
        var idle = (await h.RunAsync("idle", "--json")).Json<AgentDto>();
        var human = await h.RunAsync("members", "--team", "default");
        var leave = await h.RunAsync("leave");

        Assert.Equal(0, busy.ExitCode);
        Assert.Equal(AgentStatus.Busy, afterBusy.Single(a => a.Name == "dev-1").Status);
        Assert.Equal(AgentStatus.Idle, idle.Status);
        Assert.Contains("dev-1@default", human.Out);
        Assert.Contains("human", human.Out);
        Assert.Equal(0, leave.ExitCode);
    }

    [Fact]
    public async Task Unknown_agent_has_no_token_and_gets_unauthorized()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("--as", "ghost", "inbox");

        Assert.Equal(3, res.ExitCode);
        Assert.StartsWith("error[unauthorized]", res.Error);
        Assert.Contains("team join ghost", res.Error);
    }
}
