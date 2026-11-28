using AgentTeam.Contracts;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>
/// Server restart and revoked link while the page is open (spec edge cases, FR-025, SC-006, board-ui.md "Behaviour").
/// </summary>
public sealed class ResilienceTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Fact]
    public async Task After_a_server_restart_the_page_reconnects_and_catches_up_without_duplicates()
    {
        var project = await board.SeedProjectAsync("resilience-restart");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1");
        var before = await seed.SendAsync(dev, ["human"], MessageType.Info, "before the restart");
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        var live = await seed.SendAsync(dev, ["human"], MessageType.Info, "while live");
        await Expect(page.GetByTestId($"msg-{live.Id}")).ToBeVisibleAsync(new() { Timeout = 3000 });

        await board.StopServerAsync();
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("reconnecting", new() { Timeout = 5000 });
        await Expect(page.GetByTestId("conn-message")).ToBeVisibleAsync();
        // Stay down long enough for the page's retry backoff (1 s, 2 s, 5 s…) to be in a longer wait when it comes back.
        await page.WaitForTimeoutAsync(4000);

        await board.StartServerAsync();
        // Sent before the page is back: it must arrive through the catch-up (Last-Event-ID), exactly once.
        var missed = await seed.SendAsync(dev, ["human"], MessageType.Bug, "sent while the page was away");
        var task = await seed.CreateTaskAsync("Created while the page was away");

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live", new() { Timeout = 10000 });
        await Expect(page.GetByTestId("conn-message")).ToBeHiddenAsync();
        await Expect(page.GetByTestId($"msg-{missed.Id}")).ToBeVisibleAsync(new() { Timeout = 3000 });
        await Expect(page.GetByTestId($"card-{task.Number}")).ToBeVisibleAsync(new() { Timeout = 3000 });
        var after = await seed.SendAsync(dev, ["human"], MessageType.Info, "after the reconnect");
        await Expect(page.GetByTestId($"msg-{after.Id}")).ToBeVisibleAsync(new() { Timeout = 3000 });

        foreach (var message in new[] { before, live, missed, after })
        {
            await Expect(page.GetByTestId($"msg-{message.Id}")).ToHaveCountAsync(1);
        }
        await Expect(page.GetByTestId("feed").Locator("[data-testid^='msg-']")).ToHaveCountAsync(4);
        await Expect(page.GetByTestId($"card-{task.Number}")).ToHaveCountAsync(1);
    }

    [Fact]
    public async Task Revoking_the_link_while_the_page_is_open_shows_unauthorized_with_the_cli_hint()
    {
        var project = await board.SeedProjectAsync("resilience-revoke");
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        using var human = board.Http(project.HumanToken);
        (await human.DeleteAsync(Routes.Fill(Routes.BoardAccess, ("projectId", project.Id)))).EnsureSuccessStatusCode();

        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("unauthorized", new() { Timeout = 7000 });
        await Expect(page.GetByTestId("conn-message")).ToContainTextAsync(
            "This board link is not valid any more. Run `team board --web` in the project folder to get a new one.");
        // It stays unauthorized: later refreshes or stream retries do not flip it back.
        await page.WaitForTimeoutAsync(6000);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("unauthorized");
    }
}
