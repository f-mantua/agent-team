using System.Text.Json;
using AgentTeam.Contracts;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed class UsageTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Fact]
    public async Task Mixed_usage_shows_measured_totals_coverage_and_holds_then_marks_an_offline_refresh()
    {
        var project = await board.SeedProjectAsync("usage");
        var seed = new ProjectSeed(board, project);
        await seed.JoinAsync("alice", Roles.Dev, cliKind: CliKind.Claude);
        await seed.JoinAsync("bob", Roles.Dev, cliKind: CliKind.Codex);
        var page = await board.NewPageAsync();
        var asOf = DateTimeOffset.Parse("2026-12-19T13:30:00Z");
        var coverage = new Dictionary<string, string>
        {
            ["input"] = "complete", ["cacheRead"] = "complete", ["cacheWrite"] = "complete",
            ["output"] = "complete", ["total"] = "complete", ["estimatedUsd"] = "complete", ["contextTokens"] = "complete",
        };
        var alice = new UsageSummary(new(10, 100, 5, 3, 118), 5, 90, 2, 1, coverage, [new("budget", asOf.AddHours(1))]);
        var bob = new UsageSummary(new(4, 6, null, 2, 12), null, null, 1, 1,
            new Dictionary<string, string>(coverage) { ["estimatedUsd"] = "unknown", ["contextTokens"] = "unknown", ["cacheWrite"] = "unknown" }, []);
        var total = new UsageSummary(new(14, 106, 5, 5, 130), 5, 90, 3, 2,
            new Dictionary<string, string>(coverage) { ["estimatedUsd"] = "partial", ["contextTokens"] = "partial", ["cacheWrite"] = "partial" }, []);
        var snapshot = new UsageSnapshot(asOf, new Dictionary<string, UsageSummary> { ["alice"] = alice, ["bob"] = bob }, total);
        var body = JsonSerializer.Serialize(snapshot, JsonSerializerOptions.Web);
        var offline = false;
        await page.RouteAsync($"**/projects/{project.Id}/usage", route =>
            Volatile.Read(ref offline)
                ? route.FulfillAsync(new() { Status = 503 })
                : route.FulfillAsync(new() { ContentType = "application/json", Body = body }));

        await page.GotoAsync(project.AccessUrl);
        await page.GetByTestId("nav-agents").ClickAsync();
        var summary = page.GetByTestId("project-usage");
        await Expect(summary).ToContainTextAsync("2026-12-19 13:30:00 UTC");
        await Expect(summary).ToContainTextAsync("$5.00 estimated (partial)");
        await Expect(summary).ToContainTextAsync("130 tokens");
        await Expect(summary).ToContainTextAsync("Cache write 5 (partial)");
        await Expect(summary).ToContainTextAsync("3 turns today");
        await Expect(summary).ToContainTextAsync("2 last hour");
        var claude = page.GetByTestId("agent-row-alice");
        await Expect(claude).ToContainTextAsync("Cache read 100");
        await Expect(claude).ToContainTextAsync("2 turns today");
        await Expect(claude).ToContainTextAsync("budget");
        await Expect(claude).ToContainTextAsync("14:30:00 UTC");
        var codex = page.GetByTestId("agent-row-bob");
        await Expect(codex).ToContainTextAsync("12 tokens");
        await Expect(codex).ToContainTextAsync("Context unknown");
        await Expect(codex).ToContainTextAsync("Cost unknown");

        Volatile.Write(ref offline, true);
        await Expect(summary).ToContainTextAsync("Usage unavailable", new() { Timeout = 10000 });
        await Expect(claude.GetByTestId("agent-row-status")).ToBeVisibleAsync();
        await Expect(claude).Not.ToContainTextAsync("$5.00");
    }
}
