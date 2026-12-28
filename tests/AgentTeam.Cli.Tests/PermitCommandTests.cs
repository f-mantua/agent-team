using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentTeam.Cli.Tests;

/// <summary>`team permit --copilot-hook` and `team permit --mcp` (specs/005 contracts/permit.md), run as the CLIs run them.</summary>
public class PermitCommandTests
{
    const string Server = "http://127.0.0.1:5199";

    static string Recorded(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Runner", "Recorded", name));

    sealed class Fixture : IAsyncDisposable
    {
        public required CliHarness H { get; init; }
        public required string ProjectId { get; init; }
        public required RunnerFiles Files { get; init; }

        /// <summary>The environment of a CLI started by the runner: AGENT_TEAM_RUNNER=1 and the runner folder.</summary>
        public CliEnvironment Env(string stdin = "", TimeProvider? time = null) => H.Environment() with
        {
            OpenStandardInput = () => new MemoryStream(Encoding.UTF8.GetBytes(stdin)),
            PollInterval = TimeSpan.FromMilliseconds(10),
            Time = time ?? TimeProvider.System,
        };

        public void WriteAgent(AgentSpec agent, string? server = null) =>
            Files.WriteAgent(new RunnerAgent(ProjectId, server ?? Server, agent));

        public TeamApiClient Human() =>
            TeamApiClient.Create(H.Environment(), Server, new CredentialStore(H.Dirs.DataDir).Get(ProjectId, "human"));

        /// <summary>Waits for the permission question of be-dev and answers it as <paramref name="from"/>.</summary>
        public async Task<MessageDto> AnswerAsync(string text, string from = "human")
        {
            using var human = Human();
            for (var i = 0; i < 1000; i++)
            {
                var thread = await human.ThreadAsync(ProjectId, "perm-be-dev", CancellationToken.None);
                if (thread.FirstOrDefault(m => m.Type == MessageType.Question) is { } q)
                {
                    // From the human's own terminal: not the agent session's environment (HOTFIX-005 refuses --as there).
                    var outside = H.Environment() with
                    {
                        Variables = H.Variables.Where(v => v.Key is not ("TEAM_AGENT" or "AGENT_TEAM_RUNNER" or "AGENT_TEAM_RUNNER_DIR"))
                            .ToDictionary(v => v.Key, v => v.Value),
                    };
                    var res = await Cli.RunAsync(outside, ["--as", from, "answer", q.Id, text]);
                    Assert.True(res.ExitCode == 0, res.Error);
                    return q;
                }
                await Task.Delay(10);
            }
            throw new TimeoutException("no permission question");
        }

        public async Task<IReadOnlyList<MessageDto>> PermissionThreadAsync()
        {
            using var human = Human();
            return await human.ThreadAsync(ProjectId, "perm-be-dev", CancellationToken.None);
        }

        public async ValueTask DisposeAsync() => await H.DisposeAsync();
    }

    static async Task<Fixture> StartAsync(bool underRunner = true)
    {
        var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        var files = RunnerFiles.For(h.Dirs.DataDir, pid, "be-dev");
        files.EnsureDirectory();
        h.Variables["TEAM_AGENT"] = "be-dev";
        if (underRunner)
        {
            h.Variables["AGENT_TEAM_RUNNER"] = "1";
            h.Variables["AGENT_TEAM_RUNNER_DIR"] = files.Directory;
        }
        return new Fixture { H = h, ProjectId = pid, Files = files };
    }

    static AgentSpec Agent(string cli = "copilot", PermissionProfile profile = PermissionProfile.Ask, string[]? allow = null, int timeoutMinutes = 15) => new()
    {
        Name = "be-dev",
        Role = "dev",
        Cli = cli,
        Workdir = "/work/shop",
        Permissions = profile,
        Allow = allow ?? [],
        PermissionTimeoutMinutes = timeoutMinutes,
    };

    // ---- Copilot hook -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Hook_outside_a_runner_prints_nothing_and_asks_nobody()
    {
        await using var f = await StartAsync(underRunner: false);

        var res = await Cli.RunAsync(f.Env(Recorded("copilot-permission-request.json")), ["permit", "--copilot-hook"]);

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("", res.Out);
        Assert.Empty(await f.PermissionThreadAsync());
    }

    [Fact]
    public async Task Hook_prints_nothing_when_an_allow_rule_matches()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent(allow: ["shell(touch)"]));

        var res = await Cli.RunAsync(f.Env(Recorded("copilot-permission-request.json")), ["permit", "--copilot-hook"]);

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("", res.Out);
        Assert.Empty(await f.PermissionThreadAsync());
    }

    [Theory]
    [InlineData(PermissionProfile.ReadOnly)]
    [InlineData(PermissionProfile.Trusted)]
    public async Task Hook_prints_nothing_for_profiles_without_permit(PermissionProfile profile)
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent(profile: profile));

        var res = await Cli.RunAsync(f.Env(Recorded("copilot-permission-request.json")), ["permit", "--copilot-hook"]);

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("", res.Out);
        Assert.Empty(await f.PermissionThreadAsync());
    }

    [Fact]
    public async Task Hook_asks_human_and_allows_on_yes()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent());

        var run = Cli.Start(f.Env(Recorded("copilot-permission-request.json")), ["permit", "--copilot-hook"]);
        var q = await f.AnswerAsync("yes");
        var res = await run.Completion;

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("""{"behavior":"allow"}""", res.Out.Trim());
        Assert.Equal("Permission request from be-dev (copilot). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"bash\", input command=\"touch perm-test.txt\", in \"/work/shop\"", q.Body);
    }

    [Fact]
    public async Task Hook_denies_with_the_human_answer()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent());

        var run = Cli.Start(f.Env(Recorded("copilot-permission-request.json")), ["permit", "--copilot-hook"]);
        await f.AnswerAsync("no, use a temp folder");
        var res = await run.Completion;

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("""{"behavior":"deny","message":"human said: no, use a temp folder"}""", res.Out.Trim());
    }

    [Fact]
    public async Task Hook_denies_when_human_does_not_answer_in_time()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent(timeoutMinutes: 1));
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow); // the test server (real clock) refuses a question that expires in the past

        var run = Cli.Start(f.Env(Recorded("copilot-permission-request.json"), time), ["permit", "--copilot-hook"]);
        while ((await f.PermissionThreadAsync()).Count == 0)
            await Task.Delay(10);
        while (!run.Completion.IsCompleted)
        {
            time.Advance(TimeSpan.FromSeconds(10));
            await Task.WhenAny(run.Completion, Task.Delay(10));
        }
        var res = await run.Completion;

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("""{"behavior":"deny","message":"no answer from human in 1 minutes"}""", res.Out.Trim());
    }

    [Fact]
    public async Task Hook_writes_the_pending_permission_then_removes_it_and_logs_the_verdict()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent());

        var run = Cli.Start(f.Env(Recorded("copilot-permission-request.json")), ["permit", "--copilot-hook"]);
        while ((await f.PermissionThreadAsync()).Count == 0)
            await Task.Delay(10);
        PendingPermission? pending = null;
        for (var i = 0; i < 500 && (pending = f.Files.ReadPermission()) is null; i++)
            await Task.Delay(10);
        var q = await f.AnswerAsync("yes");
        await run.Completion;

        Assert.Equal(q.Id, pending?.QuestionId);
        Assert.Equal("bash", pending?.Tool);
        Assert.Null(f.Files.ReadPermission());
        var log = File.ReadAllLines(f.Files.LogPath).Select(l => JsonNode.Parse(l)!).Single(l => (string?)l["event"] == "permission");
        Assert.Equal("runner", (string?)log["kind"]);
        Assert.Equal(q.Id, (string?)log["questionId"]);
        Assert.Equal("allow", (string?)log["verdict"]);
        Assert.Equal("human", (string?)log["by"]);
    }

    [Fact]
    public async Task Hook_denies_when_the_server_is_down()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent(), server: $"http://127.0.0.1:{WaitCommandTests.ClosedPort()}");
        var env = f.Env(Recorded("copilot-permission-request.json")) with { HttpHandler = null };

        var res = await Cli.RunAsync(env, ["permit", "--copilot-hook"]);

        Assert.Equal(0, res.ExitCode);
        var output = JsonNode.Parse(res.Out)!;
        Assert.Equal("deny", (string?)output["behavior"]);
        Assert.StartsWith("team permit failed: ", (string?)output["message"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"hookName":"permissionRequest"}""")]
    public async Task Hook_denies_an_unreadable_request(string stdin)
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent());

        var res = await Cli.RunAsync(f.Env(stdin), ["permit", "--copilot-hook"]);

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("deny", (string?)JsonNode.Parse(res.Out)!["behavior"]);
        Assert.Empty(await f.PermissionThreadAsync());
    }

    // ---- Claude MCP server --------------------------------------------------------------------------------------

    static async Task<(McpClient Client, Func<Task<CliResult>> Stop)> StartMcpAsync(Fixture f)
    {
        var toServer = new Pipe();
        var fromServer = new Pipe();
        var env = f.Env() with
        {
            OpenStandardInput = () => toServer.Reader.AsStream(),
            OpenStandardOutput = () => fromServer.Writer.AsStream(),
        };
        var run = Cli.Start(env, ["permit", "--mcp"]);
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), fromServer.Reader.AsStream()));
        return (client, async () =>
        {
            await client.DisposeAsync();
            await toServer.Writer.CompleteAsync();
            var res = await run.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            run.Dispose();
            return res;
        });
    }

    static Dictionary<string, object?> RecordedCallArguments()
    {
        var call = JsonDocument.Parse(Recorded("claude-permit-tools-call.json")).RootElement;
        var args = call.GetProperty("params").GetProperty("arguments");
        return args.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
    }

    static JsonNode ResultJson(CallToolResult result) =>
        JsonNode.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text)!;

    [Fact]
    public async Task Mcp_server_lists_the_approve_tool()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent("claude"));
        var (client, stop) = await StartMcpAsync(f);

        var tools = await client.ListToolsAsync();

        var tool = Assert.Single(tools);
        Assert.Equal("approve", tool.Name);
        var schema = tool.JsonSchema;
        Assert.Equal(["tool_name", "input"], schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("team-permit", client.ServerInfo?.Name);
        Assert.Equal(0, (await stop()).ExitCode);
    }

    [Fact]
    public async Task Mcp_approve_allows_on_yes_with_the_input_unchanged()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent("claude"));
        var (client, stop) = await StartMcpAsync(f);

        var call = client.CallToolAsync("approve", RecordedCallArguments());
        var q = await f.AnswerAsync("yes");
        var result = ResultJson(await call);

        Assert.Equal("Permission request from be-dev (claude). Answer yes or no. The request, all of the last line, as the agent wrote it:\ntool \"Bash\", input command=\"echo hello > a.txt\", description=\"Write hello to a.txt\", in \"" + f.H.Dirs.Project + "\"", q.Body);
        Assert.Equal("allow", (string?)result["behavior"]);
        Assert.Equal("echo hello > a.txt", (string?)result["updatedInput"]!["command"]);
        Assert.Equal("Write hello to a.txt", (string?)result["updatedInput"]!["description"]);
        Assert.Equal(0, (await stop()).ExitCode);
    }

    [Fact]
    public async Task Mcp_approve_denies_with_the_human_answer()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent("claude"));
        var (client, stop) = await StartMcpAsync(f);

        var call = client.CallToolAsync("approve", RecordedCallArguments());
        await f.AnswerAsync("no");
        var result = ResultJson(await call);

        Assert.Equal("""{"behavior":"deny","message":"human said: no"}""", result.ToJsonString());
        Assert.Equal(0, (await stop()).ExitCode);
    }

    [Fact]
    public async Task Mcp_approve_denies_when_the_server_is_down()
    {
        await using var f = await StartAsync();
        f.WriteAgent(Agent("claude"), server: $"http://127.0.0.1:{WaitCommandTests.ClosedPort()}");
        var toServer = new Pipe();
        var fromServer = new Pipe();
        var env = f.Env() with
        {
            HttpHandler = null,
            OpenStandardInput = () => toServer.Reader.AsStream(),
            OpenStandardOutput = () => fromServer.Writer.AsStream(),
        };
        var run = Cli.Start(env, ["permit", "--mcp"]);
        await using var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), fromServer.Reader.AsStream()));

        var result = ResultJson(await client.CallToolAsync("approve", RecordedCallArguments()));

        Assert.Equal("deny", (string?)result["behavior"]);
        Assert.StartsWith("team permit failed: ", (string?)result["message"], StringComparison.Ordinal);
        await toServer.Writer.CompleteAsync();
        Assert.Equal(0, (await run.Completion.WaitAsync(TimeSpan.FromSeconds(10))).ExitCode);
    }

    // ---- command line and hook file -----------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("--mcp --copilot-hook")]
    [InlineData("--copilot-hook --claude-hook")]
    public async Task Permit_needs_exactly_one_entry_point(string options)
    {
        await using var f = await StartAsync();

        var res = await Cli.RunAsync(f.Env(), ["permit", .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)]);

        Assert.Equal(2, res.ExitCode);
        Assert.Contains("validation_error", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Hook_file_runs_permit_with_a_timeout_above_the_longest_allowed_permission_timeout()
    {
        // Not project-dependent (the file is global): (60 + 10 + 120 + 1) x 60, the largest lead limit, undo window
        // and permissionTimeoutMinutes of agents.json.
        var json = JsonNode.Parse(CopilotHookFile.Content("/opt/team/team"))!;

        Assert.Equal(1, (int)json["version"]!);
        var hook = json["hooks"]!["permissionRequest"]!.AsArray().Single()!;
        Assert.Equal("command", (string?)hook["type"]);
        Assert.Equal("'/opt/team/team' permit --copilot-hook", (string?)hook["bash"]);
        Assert.Equal("& '/opt/team/team' permit --copilot-hook", (string?)hook["powershell"]);
        Assert.Equal(11460, (int)hook["timeoutSec"]!);
    }

    [Fact]
    public void Hook_file_quotes_a_path_with_quotes_for_each_shell()
    {
        var hook = JsonNode.Parse(CopilotHookFile.Content("/home/o'neil/bin/team"))!["hooks"]!["permissionRequest"]![0]!;

        Assert.Equal("""'/home/o'\''neil/bin/team' permit --copilot-hook""", (string?)hook["bash"]);
        Assert.Equal("& '/home/o''neil/bin/team' permit --copilot-hook", (string?)hook["powershell"]);
        Assert.Equal(11460, (int)hook["timeoutSec"]!);
    }

    [Fact]
    public void Hook_file_lives_in_copilot_home_or_in_the_user_folder()
    {
        var dirs = new TempDirs();
        using (dirs)
        {
            var env = Cli.Offline(dirs);
            Assert.Equal(Path.Combine(dirs.Home, ".copilot", "hooks", "agent-team.json"), CopilotHookFile.PathFor(env));

            var custom = env with { Variables = new Dictionary<string, string?> { ["COPILOT_HOME"] = "/opt/copilot" } };
            Assert.Equal(Path.Combine("/opt/copilot", "hooks", "agent-team.json"), CopilotHookFile.PathFor(custom));
        }
    }
}
