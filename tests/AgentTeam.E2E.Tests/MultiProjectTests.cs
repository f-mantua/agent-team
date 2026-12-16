using System.Diagnostics;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>US8 / SC-009 / SC-010: two projects on the same server, same-named agents, no crossover.</summary>
public class MultiProjectTests
{
    [Fact]
    public async Task Two_projects_with_same_agent_names_never_cross()
    {
        await using var h = await E2EHarness.StartAsync();
        var p1 = h.NewProjectDir("shop");
        var p2 = h.NewProjectDir("app");

        var sw = Stopwatch.StartNew();
        await h.InitProjectAsync(p1, "shop", ("dev-1", "dev"), ("tester", "tester"));
        Assert.True(sw.Elapsed < TimeSpan.FromMinutes(1), $"SC-010: project ready after {sw.Elapsed}");
        await h.InitProjectAsync(p2, "app", ("dev-1", "dev"), ("dev-2", "dev"), ("tester", "tester"));

        var conflict = await h.TeamAsync(h.NewProjectDir("shop-again"), "--server", h.ServerUrl, "init", "--name", "shop");
        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ProjectNameConflict), conflict.ExitCode);

        await Task.WhenAll(Enumerable.Range(0, 5).SelectMany(i => new[]
        {
            h.TeamAsync(p1, "--as", "dev-1", "send", "tester", $"shop {i}"),
            h.TeamAsync(p2, "--as", "dev-1", "send", "tester", $"app {i}"),
            h.TeamAsync(p2, "--as", "dev-2", "send", "tester", $"app2 {i}"),
        }));

        var shopInbox = (await h.TeamAsync(p1, "--as", "tester", "--json", "inbox")).Json<List<MessageDto>>();
        var appInbox = (await h.TeamAsync(p2, "--as", "tester", "--json", "inbox")).Json<List<MessageDto>>();
        Assert.Equal(5, shopInbox.Count);
        Assert.All(shopInbox, m => Assert.StartsWith("shop", m.Body));
        Assert.Equal(10, appInbox.Count);
        Assert.All(appInbox, m => Assert.StartsWith("app", m.Body));
        Assert.NotEqual(shopInbox[0].ProjectId, appInbox[0].ProjectId);

        // From a subfolder you stay in your own project.
        var sub = Directory.CreateDirectory(Path.Combine(p1, "src", "auth")).FullName;
        Assert.Equal(5, (await h.TeamAsync(sub, "--as", "tester", "--json", "inbox")).Json<List<MessageDto>>().Count);
    }
}
