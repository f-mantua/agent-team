using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>
/// 010 T027 (US3), the board half (the console half is in AgentTeam.E2E.Tests): the human blocks a lead's approval within
/// its undo window from the board's answer link, against the real server. The agent polls all the time, as `team permit` does.
/// </summary>
public sealed class PermissionBlockTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Fact]
    public async Task Block_on_the_board_within_the_window_reaches_the_polling_agent_and_the_feed_has_both_answers()
    {
        var ct = TestContext.Current.CancellationToken;
        var project = await board.SeedProjectAsync("block-e2e");
        var seed = new ProjectSeed(board, project);
        var leadToken = await seed.JoinAsync("tl", Roles.Lead);
        await seed.SetBusyAsync(leadToken);
        using var lead = board.Http(leadToken);
        using var dev = board.Http(await seed.JoinAsync("dev-1"));
        var access = await seed.AnswerAccessAsync();
        var page = await board.NewPageAsync();
        await page.GotoAsync(access.Url);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");

        var path = Routes.Fill(Routes.Permissions, ("projectId", project.Id));
        var created = await dev.PostAsJsonAsync(path, new CreatePermissionRequest
        {
            Tool = "Bash", Request = "make all", Route = PermissionRoute.Lead, Reason = "not covered by a rule", UndoSeconds = 30,
        }, TeamJson.Options, ct);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(ct));
        var asked = (await created.Content.ReadFromJsonAsync<PermissionDto>(TeamJson.Options, ct))!;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var agent = PollUntilClosedAsync(dev, $"{path}/{asked.Id}", stop.Token);
        var clock = Stopwatch.StartNew();
        var approved = await lead.PostAsJsonAsync($"{path}/{asked.Id}/answer", new { verdict = "approve", reason = "part of the task" }, ct);
        Assert.True(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync(ct));

        var window = page.GetByTestId($"undo-{asked.Id}");
        await Expect(window).ToContainTextAsync("make all", new() { Timeout = 10000 });
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"SC-004: shown after {clock.Elapsed}");
        await Expect(window).ToContainTextAsync("part of the task");
        Assert.False(agent.IsCompleted, "nothing runs while the window is open");
        await window.GetByRole(AriaRole.Button, new() { Name = "Block" }).ClickAsync();

        var final = await agent.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(PermissionState.Blocked, final.State);
        Assert.Contains("human blocked", final.Message, StringComparison.Ordinal);
        await Expect(window).ToHaveCountAsync(0);
        var rows = page.GetByTestId("feed").Locator(".type-permission.msg");
        await Expect(rows).ToHaveCountAsync(2);
        await Expect(rows.First).ToContainTextAsync("blocked");
        await Expect(rows.Last).ToContainTextAsync("Lead approved");
        await stop.CancelAsync();
    }

    private static async Task<PermissionDto> PollUntilClosedAsync(HttpClient http, string path, CancellationToken ct)
    {
        while (true)
        {
            var p = (await http.GetFromJsonAsync<PermissionDto>(path, TeamJson.Options, ct))!;
            if (p.State is PermissionState.Allowed or PermissionState.Denied or PermissionState.Blocked)
            {
                return p;
            }
            await Task.Delay(500, ct);
        }
    }
}
