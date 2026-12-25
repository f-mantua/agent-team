using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>Scenarios US2, US4, US7 with the CLI on the real stack (quickstart §4–§6).</summary>
public class ScenarioTests
{
    [Fact]
    public async Task Human_watches_everything_directs_and_asks()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var watchOut = new StringWriter();
        var watch = AgentTeam.Cli.CliApp.RunAsync(["--json", "watch"], h.Env(dir) with { Out = watchOut, Error = new StringWriter() }, cts.Token);
        await Task.Delay(300);

        await h.TeamAsync(dir, "--as", "dev-1", "send", "tester", "regular work");
        await h.TeamAsync(dir, "send", "dev-1", "logout first", "--type", "directive");
        var inbox = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "inbox")).Json<List<MessageDto>>();
        Assert.Equal(MessageType.Directive, inbox[0].Type);

        var ask = h.TeamAsync(dir, "--json", "ask", "tester", "how far along are you?", "--wait", "15");
        MessageDto? question = null;
        for (var i = 0; i < 50 && question is null; i++)
        {
            question = (await h.TeamAsync(dir, "--as", "tester", "--json", "inbox")).Json<List<MessageDto>>()
                .FirstOrDefault(m => m.Type == MessageType.Question);
            await Task.Delay(100);
        }
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "tester", "answer", question!.Id, "tests at 50%")).ExitCode);
        var answered = await ask;
        Assert.Equal(0, answered.ExitCode);
        Assert.Contains("tests at 50%", answered.Out);

        await Task.Delay(500);
        await cts.CancelAsync();
        await watch;
        var seen = watchOut.ToString();
        Assert.Contains("regular work", seen);
        Assert.Contains("logout first", seen);
        Assert.Contains("tests at 50%", seen);
    }

    [Fact]
    public async Task Lead_runs_the_board_with_concurrent_claims_and_blocked_notification()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("tl", "lead"), ("dev-1", "dev"), ("dev-2", "dev"));
        Assert.Equal(0, (await h.TeamAsync(dir, "team", "lead", "default", "tl")).ExitCode);

        await h.TeamAsync(dir, "--as", "tl", "task", "add", "Login", "--assign", "dev-1");
        await h.TeamAsync(dir, "--as", "tl", "task", "add", "Logout");
        await h.TeamAsync(dir, "--as", "tl", "task", "add", "Cart");
        Assert.Contains((await h.TeamAsync(dir, "--as", "dev-1", "--json", "inbox")).Json<List<MessageDto>>(), m => m.Type == MessageType.Task);

        var claims = await Task.WhenAll(
            h.TeamAsync(dir, "--as", "dev-1", "task", "claim", "T-2"),
            h.TeamAsync(dir, "--as", "dev-2", "task", "claim", "T-2"));
        Assert.Single(claims, c => c.ExitCode == 0);
        Assert.Single(claims, c => c.ExitCode == ErrorCatalog.ExitCode(ErrorCodes.TaskAlreadyClaimed));

        await h.TeamAsync(dir, "--as", "dev-1", "task", "move", "T-1", "doing");
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "dev-1", "task", "move", "T-1", "blocked", "--reason", "login API missing")).ExitCode);
        var leadInbox = (await h.TeamAsync(dir, "--as", "tl", "--json", "inbox")).Json<List<MessageDto>>();
        Assert.Contains(leadInbox, m => m.Type == MessageType.Status && m.Body.Contains("login API missing"));

        var board = (await h.TeamAsync(dir, "--json", "board")).Json<List<TaskDto>>();
        Assert.Equal([TaskState.Blocked, TaskState.Doing, TaskState.Todo], board.Select(t => t.Status));
    }

    [Fact]
    public async Task Two_teams_with_broadcast_rules()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("be-lead", "lead"), ("dev-1", "dev"));
        Assert.Equal(0, (await h.TeamAsync(dir, "team", "create", "frontend")).ExitCode);
        foreach (var name in new[] { "fe-1", "fe-2" })
        {
            var invite = await h.TeamAsync(dir, "invite", name, "--role", "dev", "--team", "frontend");
            Assert.Equal(0, invite.ExitCode);
            var env = h.Env(dir) with { In = new StringReader(invite.Out) };
            Assert.Equal(0, await AgentTeam.Cli.CliApp.RunAsync(["join", name, "--role", "dev", "--team", "frontend", "--invite-stdin"], env));
        }

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.BroadcastForbidden), (await h.TeamAsync(dir, "--as", "dev-1", "send", "@frontend", "hello")).ExitCode);
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "fe-1", "send", "@frontend", "just us")).ExitCode);
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "be-lead", "send", "@frontend", "signatures published")).ExitCode);
        Assert.Equal(0, (await h.TeamAsync(dir, "send", "@all", "release at 6pm", "--type", "directive")).ExitCode);

        var fe2 = (await h.TeamAsync(dir, "--as", "fe-2", "--json", "inbox")).Json<List<MessageDto>>().Select(m => m.Body).ToList();
        Assert.Equal(["release at 6pm", "just us", "signatures published"], fe2);
        var dev1 = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "inbox")).Json<List<MessageDto>>().Select(m => m.Body).ToList();
        Assert.Equal(["release at 6pm"], dev1);
    }
}
