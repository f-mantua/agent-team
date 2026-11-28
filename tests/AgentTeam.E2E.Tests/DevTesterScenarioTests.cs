using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>US1 / SC-002: 5 handoff → bug rounds with no human intervention, zero losses or duplicates.</summary>
public class DevTesterScenarioTests
{
    [Fact]
    public async Task Five_rounds_of_handoff_and_bug_through_the_real_stack()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));

        for (var round = 1; round <= 5; round++)
        {
            // The tester waits in the background, the dev delivers.
            var testerWait = h.TeamAsync(dir, "--as", "tester", "--json", "wait", "--timeout", "20");
            await Task.Delay(100);
            var sent = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "tester", $"handoff {round}",
                "--type", "handoff", "--thread", "login", "--ref", "branch:feat/login:pushed")).Json<MessageDto>();
            var woke = (await testerWait).Json<List<MessageDto>>();
            Assert.Equal(sent.Id, Assert.Single(woke).Id);
            Assert.Equal(0, (await h.TeamAsync(dir, "--as", "tester", "ack", sent.Id)).ExitCode);

            // The dev waits, the tester reports the bug.
            var devWait = h.TeamAsync(dir, "--as", "dev-1", "--json", "wait", "--timeout", "20");
            await Task.Delay(100);
            var bug = (await h.TeamAsync(dir, "--as", "tester", "--json", "send", "dev-1", $"bug {round}",
                "--type", "bug", "--thread", "login", "--reply-to", sent.Id)).Json<MessageDto>();
            Assert.Equal(bug.Id, Assert.Single((await devWait).Json<List<MessageDto>>()).Id);
            Assert.Equal(0, (await h.TeamAsync(dir, "--as", "dev-1", "ack", "--all")).ExitCode);
        }

        var thread = (await h.TeamAsync(dir, "--json", "thread", "login")).Json<List<MessageDto>>();
        Assert.Equal(10, thread.Count);
        Assert.Equal(10, thread.Select(m => m.Id).Distinct().Count());
        Assert.Equal(Enumerable.Range(0, 10).Select(i => i % 2 == 0 ? MessageType.Handoff : MessageType.Bug), thread.Select(m => m.Type));
        Assert.Empty((await h.TeamAsync(dir, "--as", "tester", "--json", "inbox")).Json<List<MessageDto>>());
        Assert.Empty((await h.TeamAsync(dir, "--as", "dev-1", "--json", "inbox")).Json<List<MessageDto>>());
    }
}
