using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>US2: the team panel (contracts/board-ui.md "Agent row", spec FR-008–FR-011).</summary>
public sealed class TeamPanelTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static readonly LocatorAssertionsToHaveTextOptions Within3s = new() { Timeout = 3000 };
    private static readonly LocatorAssertionsToContainTextOptions Contains3s = new() { Timeout = 3000 };

    [Fact]
    public async Task Each_agent_shows_team_role_cli_status_current_task_and_reservations()
    {
        var project = await board.SeedProjectAsync("team-rows");
        var seed = new ProjectSeed(board, project);
        var dev = await seed.JoinAsync("dev-1", Roles.Dev, cliKind: CliKind.Claude);
        var tester = await seed.JoinAsync("tester", Roles.Tester, cliKind: CliKind.Copilot);
        var task = await seed.CreateTaskAsync("Login page");
        await seed.ClaimAsync(dev, task.Id);
        await seed.SetBusyAsync(dev);
        await seed.ReserveAsync(dev, "src/auth/**");
        _ = seed.WaitAsync(tester);

        var page = await board.OpenBoardAsync(project);

        var devRow = page.GetByTestId("agent-dev-1");
        await Expect(devRow.GetByTestId("agent-status")).ToHaveTextAsync("busy");
        await Expect(devRow).ToContainTextAsync("default");
        await Expect(devRow).ToContainTextAsync("dev");
        await Expect(devRow).ToContainTextAsync("claude");
        await Expect(devRow.GetByTestId("agent-tasks")).ToContainTextAsync(task.Number);
        await Expect(devRow.GetByTestId("agent-reservations")).ToContainTextAsync("src/auth/**");
        await Expect(devRow.GetByTestId("agent-unread")).ToHaveTextAsync("0");
        await Expect(devRow).Not.ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\battention\b"));

        var testerRow = page.GetByTestId("agent-tester");
        await Expect(testerRow.GetByTestId("agent-status")).ToHaveTextAsync("waiting", new() { Timeout = 7000 });
        await Expect(testerRow).ToContainTextAsync("copilot");
        await Expect(page.GetByTestId("agent-human")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Agents_with_unread_messages_not_waiting_or_offline_need_attention()
    {
        var project = await board.SeedProjectAsync("team-attention");
        var seed = new ProjectSeed(board, project);
        await seed.JoinAsync("dev-3");
        // dev-3 then stays silent for longer than the offline threshold (10 min); the others are active afterwards.
        board.Time.Advance(TimeSpan.FromMinutes(11));
        var lead = await seed.JoinAsync("tech-lead", Roles.Lead);
        await seed.JoinAsync("dev-2");
        for (var i = 0; i < 3; i++)
        {
            await seed.SendAsync(lead, ["dev-2"], MessageType.Info, $"ping {i}");
        }

        var page = await board.OpenBoardAsync(project);

        var unread = page.GetByTestId("agent-dev-2");
        await Expect(unread.GetByTestId("agent-unread")).ToHaveTextAsync("3");
        await Expect(unread).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\battention\b"));
        await Expect(unread.GetByTestId("agent-attention")).ToHaveTextAsync("unread messages, not waiting");

        var offline = page.GetByTestId("agent-dev-3");
        await Expect(offline.GetByTestId("agent-status")).ToHaveTextAsync("offline");
        await Expect(offline).ToHaveClassAsync(new System.Text.RegularExpressions.Regex(@"\battention\b"));
        await Expect(offline.GetByTestId("agent-attention")).ToHaveTextAsync("offline");

        await Expect(page.GetByTestId("agent-tech-lead").GetByTestId("agent-attention")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Changes_show_up_without_reload()
    {
        var project = await board.SeedProjectAsync("team-live");
        var seed = new ProjectSeed(board, project);
        var lead = await seed.JoinAsync("tech-lead", Roles.Lead);
        var dev = await seed.JoinAsync("dev-1");
        var tester = await seed.JoinAsync("tester", Roles.Tester);
        var task = await seed.CreateTaskAsync("Login page");
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        await Expect(page.GetByTestId("agent-dev-1").GetByTestId("agent-status")).ToHaveTextAsync("idle");

        await seed.ClaimAsync(dev, task.Id);
        await Expect(page.GetByTestId("agent-dev-1").GetByTestId("agent-tasks")).ToContainTextAsync(task.Number, Contains3s);

        await seed.ReserveAsync(dev, "src/auth/**");
        await Expect(page.GetByTestId("agent-dev-1").GetByTestId("agent-reservations")).ToContainTextAsync("src/auth/**", Contains3s);

        await seed.SendAsync(lead, ["dev-1"], MessageType.Info, "hello");
        await Expect(page.GetByTestId("agent-dev-1").GetByTestId("agent-unread")).ToHaveTextAsync("1", Within3s);

        // A wait has no event of its own: the 5 s refresh picks it up.
        _ = seed.WaitAsync(tester);
        await Expect(page.GetByTestId("agent-tester").GetByTestId("agent-status")).ToHaveTextAsync("waiting", new() { Timeout = 7000 });

        await seed.JoinAsync("newcomer");
        await Expect(page.GetByTestId("agent-newcomer")).ToBeVisibleAsync(new() { Timeout = 3000 });
    }
}
