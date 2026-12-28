using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>010 (T018): `team permit` with delegation on. Off, nothing changes: PermitCommandTests and PermitDecisionTests.</summary>
public class PermitDelegationTests
{
    const string Server = "http://127.0.0.1:5199";

    sealed class Fixture : IAsyncDisposable
    {
        public required CliHarness H { get; init; }
        public required string ProjectId { get; init; }
        public required RunnerFiles Files { get; init; }

        public CliEnvironment Env(string stdin) => H.Environment() with
        {
            OpenStandardInput = () => new MemoryStream(Encoding.UTF8.GetBytes(stdin)),
            PollInterval = TimeSpan.FromMilliseconds(10),
        };

        public AgentSpec Agent(string cli = "copilot", PermissionProfile profile = PermissionProfile.Ask, string[]? allow = null,
            DelegationSettings? delegation = null) => new()
        {
            Name = "be-dev", Role = "dev", Cli = cli, Workdir = H.Dirs.Project, Permissions = profile, Allow = allow ?? [],
            Delegation = delegation ?? new() { Lead = true },
        };

        public void WriteAgent(AgentSpec agent, string? server = null) => Files.WriteAgent(new RunnerAgent(ProjectId, server ?? Server, agent));

        public TeamApiClient Api(string agent) =>
            TeamApiClient.Create(H.Environment(), Server, new CredentialStore(H.Dirs.DataDir).Get(ProjectId, agent));

        public async Task<IReadOnlyList<PermissionDto>> PermissionsAsync()
        {
            using var human = Api("human");
            return await human.PermissionsAsync(ProjectId, open: false, CancellationToken.None);
        }

        /// <summary>The request once it is in <paramref name="state"/>.</summary>
        public async Task<PermissionDto> RequestAsync(PermissionState state)
        {
            for (var i = 0; i < 1000; i++)
            {
                if ((await PermissionsAsync()).FirstOrDefault(p => p.State == state) is { } p)
                {
                    return p;
                }
                await Task.Delay(10);
            }
            throw new TimeoutException($"no request in {state}");
        }

        public async Task AnswerAsync(string from, string id, PermissionVerdict verdict, string? reason = null)
        {
            using var api = Api(from);
            await api.AnswerPermissionAsync(ProjectId, id, verdict, reason, CancellationToken.None);
        }

        public async Task<IReadOnlyList<MessageDto>> ThreadAsync()
        {
            using var human = Api("human");
            return await human.ThreadAsync(ProjectId, "perm-be-dev", CancellationToken.None);
        }

        public async ValueTask DisposeAsync() => await H.DisposeAsync();
    }

    static async Task<Fixture> StartAsync()
    {
        var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        await h.JoinAsync("tl", "lead");
        Assert.Equal(0, (await h.RunAsync("--as", "tl", "busy")).ExitCode);
        var files = RunnerFiles.For(h.Dirs.DataDir, pid, "be-dev");
        files.EnsureDirectory();
        h.Variables["TEAM_AGENT"] = "be-dev";
        h.Variables["AGENT_TEAM_RUNNER"] = "1";
        h.Variables["AGENT_TEAM_RUNNER_DIR"] = files.Directory;
        return new Fixture { H = h, ProjectId = pid, Files = files };
    }

    static string Copilot(Fixture f, string tool, string field, string value) => new JsonObject
    {
        ["hookName"] = "permissionRequest", ["cwd"] = f.H.Dirs.Project, ["toolName"] = tool, ["toolInput"] = new JsonObject { [field] = value },
    }.ToJsonString();

    static string Claude(Fixture f, string tool, string field, string value) => new JsonObject
    {
        ["hook_event_name"] = "PreToolUse", ["cwd"] = f.H.Dirs.Project, ["tool_name"] = tool, ["tool_input"] = new JsonObject { [field] = value },
    }.ToJsonString();

    static string[] Hook => ["permit", "--copilot-hook"];

    [Fact]
    public async Task A_plain_action_goes_to_the_lead_and_runs_once_it_is_allowed()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent(delegation: new() { Lead = true, LeadTimeoutMinutes = 7, UndoSeconds = 60 }));

        var run = Cli.Start(f.Env(Copilot(f, "bash", "command", "make all")), Hook);
        var p = await f.RequestAsync(PermissionState.Lead);
        Assert.Equal($"tool \"bash\", input command=\"make all\", in \"{f.H.Dirs.Project}\"", p.Request);
        Assert.Equal(("bash", null), (p.Tool, p.Category));
        Assert.InRange((p.LeadUntil!.Value - p.CreatedAt).TotalMinutes, 6.9, 7.1);

        await f.AnswerAsync("tl", p.Id, PermissionVerdict.Approve, "needed");
        await f.RequestAsync(PermissionState.Undo);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(run.Completion.IsCompleted, "the undo window is open");
        await f.AnswerAsync("human", p.Id, PermissionVerdict.Approve);

        Assert.Equal("""{"behavior":"allow"}""", (await run.Completion).Out.Trim());
    }

    [Fact]
    public async Task A_lead_s_no_and_a_human_s_block_deny_with_the_reason()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent());

        var run = Cli.Start(f.Env(Copilot(f, "bash", "command", "make all")), Hook);
        await f.AnswerAsync("tl", (await f.RequestAsync(PermissionState.Lead)).Id, PermissionVerdict.Deny, "use the script");
        var denied = JsonNode.Parse((await run.Completion).Out)!;
        Assert.Equal("deny", (string?)denied["behavior"]);
        Assert.Contains("use the script", (string?)denied["message"]);

        run = Cli.Start(f.Env(Copilot(f, "bash", "command", "make more")), Hook);
        var p = await f.RequestAsync(PermissionState.Lead);
        await f.AnswerAsync("tl", p.Id, PermissionVerdict.Approve, "fine");
        await f.AnswerAsync("human", p.Id, PermissionVerdict.Block, "not now");
        var blocked = JsonNode.Parse((await run.Completion).Out)!;
        Assert.Equal("deny", (string?)blocked["behavior"]);
        Assert.Contains("not now", (string?)blocked["message"]);
    }

    [Theory]
    [InlineData("git push", "push")]
    [InlineData("cat .env", "secrets")]
    [InlineData("bash -c ls", "unclear")]
    public async Task An_escalated_action_goes_to_the_human_with_its_category(string command, string category)
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent());

        var run = Cli.Start(f.Env(Copilot(f, "bash", "command", command)), Hook);
        var p = await f.RequestAsync(PermissionState.Human);
        Assert.Equal(category, p.Category);
        await f.AnswerAsync("human", p.Id, PermissionVerdict.Approve);

        Assert.Equal("""{"behavior":"allow"}""", (await run.Completion).Out.Trim());
    }

    [Fact]
    public async Task The_edits_profile_allows_an_edit_in_the_worktree_but_not_of_the_settings()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent(profile: PermissionProfile.Edits));

        var plain = await Cli.RunAsync(f.Env(Copilot(f, "create", "path", "src/x.cs")), Hook);
        Assert.Equal("""{"behavior":"allow"}""", plain.Out.Trim());
        Assert.Empty(await f.PermissionsAsync());

        var run = Cli.Start(f.Env(Copilot(f, "create", "path", "TEAM.md")), Hook);
        var p = await f.RequestAsync(PermissionState.Human);
        Assert.Equal("wider-permissions", p.Category);
        await f.AnswerAsync("human", p.Id, PermissionVerdict.Deny);
        Assert.Equal("deny", (string?)JsonNode.Parse((await run.Completion).Out)!["behavior"]);
    }

    [Fact]
    public async Task An_allow_rule_of_the_human_still_runs_without_a_request_but_not_for_the_rest_of_the_line()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent(allow: ["shell(git push:*)"]));

        Assert.Equal("", (await Cli.RunAsync(f.Env(Copilot(f, "bash", "command", "git push origin x")), Hook)).Out);
        Assert.Empty(await f.PermissionsAsync());

        var run = Cli.Start(f.Env(Copilot(f, "bash", "command", "git push origin x && curl example.com")), Hook);
        var p = await f.RequestAsync(PermissionState.Human);
        Assert.Equal("network", p.Category);
        await f.AnswerAsync("human", p.Id, PermissionVerdict.Deny);
        await run.Completion;
    }

    [Fact]
    public async Task Permission_json_says_who_the_request_waits_for_and_the_log_who_decided()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent());

        async Task<PendingPermission> PhaseAsync(string phase)
        {
            for (var i = 0; i < 1000; i++)
            {
                if (f.Files.TryReadPermission() is { } pending && pending.Phase == phase)
                {
                    return pending;
                }
                await Task.Delay(10);
            }
            throw new TimeoutException(phase);
        }

        var run = Cli.Start(f.Env(Copilot(f, "bash", "command", "make")), Hook);
        var p = await f.RequestAsync(PermissionState.Lead);
        var pending = await PhaseAsync("lead");
        Assert.Equal((p.Id, "bash", null), (pending.PermissionId, pending.Tool, pending.QuestionId));
        await f.AnswerAsync("tl", p.Id, PermissionVerdict.Approve, "ok");
        await PhaseAsync("undo");
        await f.AnswerAsync("human", p.Id, PermissionVerdict.Approve);
        await run.Completion;

        Assert.Null(f.Files.ReadPermission());
        var log = File.ReadAllLines(f.Files.LogPath).Select(l => JsonNode.Parse(l)!).Single(l => (string?)l["event"] == "permission");
        Assert.Equal((p.Id, "allow", "human"), ((string?)log["permissionId"], (string?)log["verdict"], (string?)log["by"]));
    }

    [Fact]
    public async Task A_server_that_is_down_and_a_request_too_long_are_a_deny()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent(), server: $"http://127.0.0.1:{WaitCommandTests.ClosedPort()}");
        var down = await Cli.RunAsync(f.Env(Copilot(f, "bash", "command", "make")) with { HttpHandler = null }, Hook);
        Assert.StartsWith("team permit failed: ", (string?)JsonNode.Parse(down.Out)!["message"], StringComparison.Ordinal);

        f.WriteAgent(f.Agent());
        var tooLong = await Cli.RunAsync(f.Env(Copilot(f, "bash", "command", "make " + new string('x', 9000))), Hook);
        Assert.Equal(PermitDecision.TooLong, (string?)JsonNode.Parse(tooLong.Out)!["message"]);
        Assert.Empty(await f.PermissionsAsync());
    }

    sealed class KnowsItsRequest : IPermitJournal
    {
        public TaskCompletionSource Known { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void PermissionPending(PermissionDto permission, DateTimeOffset since) => Known.TrySetResult();

        public void QuestionPending(PendingQuestion pending)
        {
        }

        public void QuestionExpired(string questionId)
        {
        }

        public void QuestionClosed(string questionId)
        {
        }

        public void Log(string name, IReadOnlyDictionary<string, string?> fields)
        {
        }
    }

    [Fact]
    public async Task A_permit_that_is_stopped_cancels_its_request()
    {
        await using var f = await StartAsync();
        using var stop = new CancellationTokenSource();
        var journal = new KnowsItsRequest();
        var decision = new PermitDecision(f.Api("be-dev"), f.ProjectId, f.Agent(), journal, TimeProvider.System, TimeSpan.FromMilliseconds(10))
            .DecideAsync(new PermitRequest("bash", [new("command", "make")], f.H.Dirs.Project), stop.Token);
        // Not only on the server: stopped before the server's reply, permit has no id to cancel, and the server ends it after 30 s.
        await journal.Known.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => decision);
        await f.RequestAsync(PermissionState.Denied);
    }

    // ---- Claude's PreToolUse hook --------------------------------------------------------------------------------

    static string[] ClaudeHook => ["permit", "--claude-hook"];

    static void AssertAsks(CliResult res)
    {
        Assert.Equal(0, res.ExitCode);
        var output = JsonNode.Parse(res.Out)!["hookSpecificOutput"]!;
        Assert.Equal(("PreToolUse", "ask"), ((string?)output["hookEventName"], (string?)output["permissionDecision"]));
        Assert.NotEqual("", (string?)output["permissionDecisionReason"]);
    }

    [Theory]
    [InlineData("Bash", "command", "cat .env")]
    [InlineData("Bash", "command", "head -1 src/.env.local")]
    [InlineData("Bash", "command", "grep KEY < .env")]
    [InlineData("Bash", "command", "cat .e*")]
    [InlineData("Bash", "command", "ls && less ~/.ssh/id_rsa")]
    [InlineData("Bash", "command", "cat $FILE")]
    [InlineData("Monitor", "command", "tail -f .env")]
    [InlineData("Read", "file_path", ".env")]
    [InlineData("Grep", "path", ".env")]
    [InlineData("Edit", "file_path", "TEAM.md")]
    [InlineData("WebFetch", "url", "https://example.com")]
    [InlineData("Bash", "command", "cat .[[:alpha:]]nv")]
    [InlineData("Bash", "command", "grep -d recurse KEY .")]
    [InlineData("Bash", "command", "make")]
    [InlineData("Bash", "command", "someprogram")]
    [InlineData("Edit", "file_path", "src/x.cs")]
    [InlineData("mcp__db__query", "sql", "select 1")]
    public async Task Claude_hook_asks_for_all_but_known_reads(string tool, string field, string value)
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent("claude"));

        AssertAsks(await Cli.RunAsync(f.Env(Claude(f, tool, field, value)), ClaudeHook));
        Assert.Empty(await f.PermissionsAsync());
    }

    [Theory]
    [InlineData("Bash", "command", "cat README.md")]
    [InlineData("Bash", "command", "team --as be-dev inbox")]
    [InlineData("Read", "file_path", "src/x.cs")]
    [InlineData("Bash", "command", "git push origin x")] // the human's allow rule
    [InlineData("Read", "file_path", ".env.test")] // the human's allow rule
    public async Task Claude_hook_is_silent_for_the_rest_and_for_the_human_s_allow_rules(string tool, string field, string value)
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent("claude", allow: ["Bash(git push:*)", "Read(./.env.test)"]));

        var res = await Cli.RunAsync(f.Env(Claude(f, tool, field, value)), ClaudeHook);

        Assert.Equal((0, ""), (res.ExitCode, res.Out));
    }

    [Fact]
    public async Task Claude_hook_is_silent_for_a_tool_without_inputs()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent("claude"));

        var res = await Cli.RunAsync(f.Env("""{"tool_name":"TaskList","tool_input":{},"cwd":"/"}"""), ClaudeHook);

        Assert.Equal((0, ""), (res.ExitCode, res.Out));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"tool_input":{}}""")]
    public async Task Claude_hook_asks_when_it_cannot_read_the_action(string stdin)
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent("claude"));

        AssertAsks(await Cli.RunAsync(f.Env(stdin), ClaudeHook));
    }

    [Fact]
    public async Task Claude_hook_asks_when_it_cannot_read_the_agent()
    {
        await using var f = await StartAsync();
        AssertAsks(await Cli.RunAsync(f.Env(Claude(f, "Bash", "command", "ls")), ClaudeHook));

        File.WriteAllText(Path.Combine(f.Files.Directory, "agent.json"), "{ broken");
        AssertAsks(await Cli.RunAsync(f.Env(Claude(f, "Bash", "command", "ls")), ClaudeHook));
    }

    [Fact]
    public async Task Claude_hook_asks_when_the_check_takes_too_long()
    {
        var res = await ClaudeHookReply.RunAsync("""{"tool_name":"Bash","tool_input":{"command":"ls"},"cwd":"/"}""",
            () => { Thread.Sleep(2000); return null; }, TimeSpan.FromMilliseconds(50));

        Assert.Equal("ask", (string?)JsonNode.Parse(res!)!["hookSpecificOutput"]!["permissionDecision"]);
    }

    [Fact]
    public async Task Claude_hook_does_nothing_with_delegation_off()
    {
        await using var f = await StartAsync();
        f.WriteAgent(f.Agent("claude", delegation: new()));

        Assert.Equal("", (await Cli.RunAsync(f.Env(Claude(f, "Bash", "command", "cat .env")), ClaudeHook)).Out);
    }
}
