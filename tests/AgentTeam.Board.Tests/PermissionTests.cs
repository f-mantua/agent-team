using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed class PermissionTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private async Task<string> DecideAsync(BoardProject project, string verdict)
    {
        var seed = new ProjectSeed(board, project);
        var token = await seed.JoinAsync("alice", Roles.Lead);
        await seed.SetBusyAsync(token);
        using var lead = board.Http(token);
        using var dev = board.Http(await seed.JoinAsync("dev-1"));
        var path = Routes.Fill(Routes.Permissions, ("projectId", project.Id));
        var created = await dev.PostAsJsonAsync(path, new { tool = "Bash", request = "make <test>", route = "lead", reason = "build" });
        var permission = await created.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PermissionDto>(TeamJson.Options);
        var result = await lead.PostAsJsonAsync($"{path}/{permission!.Id}/answer", new { verdict, reason = "reviewed build" });
        result.EnsureSuccessStatusCode();
        return permission.Id;
    }

    [Fact]
    public async Task Phone_can_block_a_live_approval_and_both_entries_survive_reload()
    {
        var project = await board.SeedProjectAsync("block");
        var access = await new ProjectSeed(board, project).AnswerAccessAsync();
        var page = await board.NewPageAsync();
        await page.SetViewportSizeAsync(360, 740);
        await page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark });
        await page.GotoAsync(access.Url);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        var id = await DecideAsync(project, "approve");
        var window = page.GetByTestId($"undo-{id}");
        await Expect(window).ToContainTextAsync("make <test>");
        await Expect(window).ToContainTextAsync("reviewed build");
        await Expect(window).ToContainTextAsync("s left");
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await window.GetByRole(AriaRole.Button, new() { Name = "Block" }).ClickAsync();
        await Expect(window).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("feed")).ToContainTextAsync("blocked");
        await page.ReloadAsync();
        var feed = page.GetByTestId("feed");
        await Expect(feed).ToContainTextAsync("blocked");
        await Expect(feed).ToContainTextAsync("approved");
        await Expect(feed).ToContainTextAsync("reviewed build");
        await Expect(feed.Locator(".type-permission.msg")).ToHaveCountAsync(2);
        await page.GetByTestId("feed-filter-type").SelectOptionAsync("permission");
        await Expect(feed.Locator(".msg")).ToHaveCountAsync(2);
    }

    [Fact]
    public async Task Write_access_alone_cannot_block()
    {
        var project = await board.SeedProjectAsync("view", write: true);
        var id = await DecideAsync(project, "approve");
        var page = await board.OpenBoardAsync(project);
        var window = page.GetByTestId($"undo-{id}");
        await Expect(window).ToContainTextAsync("answer access");
        await Expect(window.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData(409, "already_answered", "too late to block")]
    [InlineData(401, "unauthorized", "Answer access expired")]
    public async Task Refused_block_explains_the_failure_and_removes_the_control(int status, string code, string expected)
    {
        var project = await board.SeedProjectAsync("race-" + status);
        var access = await new ProjectSeed(board, project).AnswerAccessAsync();
        var id = await DecideAsync(project, "approve");
        var page = await board.NewPageAsync();
        await page.RouteAsync($"**/permissions/{id}/answer", route => route.FulfillAsync(new()
        {
            Status = status, Json = new { code, message = "It is too late to block: the action was already allowed." },
        }));
        await page.GotoAsync(access.Url);
        var button = page.GetByTestId($"undo-{id}").GetByRole(AriaRole.Button);
        await button.ClickAsync();
        await Expect(page.Locator("#permissions output")).ToContainTextAsync(expected);
        await Expect(button).ToHaveCountAsync(0);
    }

    [Theory]
    [InlineData("deny", "denied")]
    [InlineData("escalate", "passed to the human")]
    public async Task Feed_includes_lead_decisions(string verdict, string outcome)
    {
        var project = await board.SeedProjectAsync(verdict);
        await DecideAsync(project, verdict);
        var page = await board.OpenBoardAsync(project);
        var row = page.GetByTestId("feed").Locator(".type-permission.msg");
        foreach (var text in new[] { "alice", "dev-1", "make <test>", "reviewed build", outcome })
            await Expect(row).ToContainTextAsync(text);
        await Expect(row.GetByTestId("feed-time")).Not.ToBeEmptyAsync();
    }
}
