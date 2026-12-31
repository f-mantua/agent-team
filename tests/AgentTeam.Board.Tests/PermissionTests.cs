using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed class PermissionTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private async Task<string> DecideAsync(BoardProject project, string verdict, int undoSeconds = 30, string suffix = "")
    {
        var seed = new ProjectSeed(board, project);
        var token = await seed.JoinAsync("alice" + suffix, Roles.Lead);
        await seed.SetBusyAsync(token);
        using var lead = board.Http(token);
        using var dev = board.Http(await seed.JoinAsync("dev-1" + suffix));
        var path = Routes.Fill(Routes.Permissions, ("projectId", project.Id));
        var created = await dev.PostAsJsonAsync(path, new { tool = "Bash", request = "make <test>", route = "lead", reason = "build", undoSeconds });
        var permission = await created.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PermissionDto>(TeamJson.Options);
        var result = await lead.PostAsJsonAsync($"{path}/{permission!.Id}/answer", new { verdict, reason = "reviewed build" });
        result.EnsureSuccessStatusCode();
        return permission.Id;
    }

    static async Task PauseClockAsync(IPage page)
    {
        // Pause before navigation so scheduling delays cannot consume the guard interval.
        var now = DateTime.UtcNow;
        await page.Clock.InstallAsync(new() { TimeDate = now.AddHours(-1) });
        await page.Clock.PauseAtAsync(now);
    }

    [Fact]
    public async Task Removing_an_approval_guards_the_next_button_for_one_second()
    {
        var project = await board.SeedProjectAsync("shift");
        var access = await new ProjectSeed(board, project).AnswerAccessAsync();
        var first = await DecideAsync(project, "approve");
        var second = await DecideAsync(project, "approve", 60, "b");
        var page = await board.NewPageAsync();
        await PauseClockAsync(page);
        await page.GotoAsync(access.Url);
        var next = page.GetByTestId($"undo-{second}").GetByRole(AriaRole.Button);
        await Expect(next).ToBeVisibleAsync();
        var top = page.GetByTestId($"undo-{first}");
        await top.GetByRole(AriaRole.Button).ClickAsync();
        await Expect(top).ToHaveCountAsync(0);
        await Expect(page.Locator("#permissions output")).ToContainTextAsync("Blocked");
        await page.Clock.FastForwardAsync(900);
        await next.ClickAsync();
        await Expect(page.Locator("#permissions output")).ToContainTextAsync("try again");
        await Expect(next).ToBeEnabledAsync();
        await page.Clock.FastForwardAsync(150);
        await next.ClickAsync();
        await Expect(next).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Reload_preserves_both_reasons_for_a_human_block_as_plain_text()
    {
        var project = await board.SeedProjectAsync("reasons");
        var id = await DecideAsync(project, "approve");
        using var human = board.Http(project.HumanToken);
        var path = Routes.Fill(Routes.PermissionAnswer, ("projectId", project.Id), ("permissionId", id));
        var result = await human.PostAsJsonAsync(path, new { verdict = "block", reason = "hold <b>release</b>" });
        result.EnsureSuccessStatusCode();
        var page = await board.OpenBoardAsync(project);
        var outcome = page.GetByTestId($"msg-outcome-{id}");
        await Expect(outcome).ToContainTextAsync("hold <b>release</b>");
        await Expect(outcome).ToContainTextAsync("reviewed build");
    }

    [Theory]
    [InlineData(-120)]
    [InlineData(40)]
    public async Task Countdown_uses_server_time_and_ending_stays_blockable(int skew)
    {
        var project = await board.SeedProjectAsync("clock" + skew);
        var access = await new ProjectSeed(board, project).AnswerAccessAsync();
        var page = await board.NewPageAsync();
        await page.Clock.InstallAsync(new() { TimeDate = DateTime.UtcNow.AddSeconds(skew) });
        var id = await DecideAsync(project, "approve");
        await page.GotoAsync(access.Url);
        var row = page.GetByTestId($"undo-{id}");
        await Expect(row.Locator(".q-expiry")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^(2[0-9]|30)s left$"));
        // Simulate losing fresh clock samples while the server still accepts the block.
        await page.RouteAsync("**/board/view", route => route.AbortAsync());
        await page.Clock.FastForwardAsync(31000);
        await Expect(row).ToContainTextAsync("ending");
        await row.GetByRole(AriaRole.Button, new() { Name = "Block" }).ClickAsync();
        await Expect(row).ToHaveCountAsync(0);
        await Expect(page.GetByTestId("feed")).ToContainTextAsync("blocked");
    }

    [Fact]
    public async Task Earlier_deadline_under_the_pointer_requires_a_retry_after_the_pause()
    {
        var project = await board.SeedProjectAsync("sooner");
        var access = await new ProjectSeed(board, project).AnswerAccessAsync();
        var page = await board.NewPageAsync();
        await PauseClockAsync(page);
        await page.GotoAsync(access.Url);
        await Expect(page.GetByTestId("conn")).ToHaveTextAsync("live");
        var first = await DecideAsync(project, "approve", 90);
        var original = page.GetByTestId($"undo-{first}");
        var button = original.GetByRole(AriaRole.Button);
        await button.HoverAsync();
        var box = (await button.BoundingBoxAsync())!;
        var x = box.X + box.Width / 2;
        var y = box.Y + box.Height / 2;
        await page.Mouse.MoveAsync(x, y);
        var sooner = await DecideAsync(project, "approve", 30, "b");
        var replacement = page.GetByTestId($"undo-{sooner}");
        await Expect(replacement).ToBeVisibleAsync();

        await page.Mouse.ClickAsync(x, y);
        await Expect(page.Locator("#permissions output")).ToContainTextAsync("Approvals moved");
        await Expect(replacement).ToBeVisibleAsync();
        await page.Clock.FastForwardAsync(1100);
        await page.Mouse.ClickAsync(x, y);
        await Expect(replacement).ToHaveCountAsync(0);
        await Expect(page.Locator("#permissions output")).ToContainTextAsync("Blocked");
        await Expect(original).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Live_approvals_show_the_earliest_deadline_first()
    {
        var project = await board.SeedProjectAsync("deadlines");
        var first = await DecideAsync(project, "approve");
        var page = await board.OpenBoardAsync(project);
        await Expect(page.GetByTestId($"undo-{first}")).ToBeVisibleAsync();
        var last = await DecideAsync(project, "approve", 90, "b");
        var middle = await DecideAsync(project, "approve", 60, "c");
        var rows = page.Locator("#permissions article");
        await Expect(rows).ToHaveCountAsync(3);
        await Expect(rows.Nth(0)).ToHaveAttributeAsync("data-testid", $"undo-{first}");
        await Expect(rows.Nth(1)).ToHaveAttributeAsync("data-testid", $"undo-{middle}");
        await Expect(rows.Nth(2)).ToHaveAttributeAsync("data-testid", $"undo-{last}");
    }

    [Fact]
    public async Task Success_notice_disappears_after_a_few_seconds()
    {
        var project = await board.SeedProjectAsync("notice");
        var access = await new ProjectSeed(board, project).AnswerAccessAsync();
        var page = await board.NewPageAsync();
        await page.Clock.InstallAsync();
        var id = await DecideAsync(project, "approve");
        await page.GotoAsync(access.Url);
        await page.GetByTestId($"undo-{id}").GetByRole(AriaRole.Button).ClickAsync();
        await Expect(page.Locator("#permissions output")).ToContainTextAsync("Blocked");
        await page.Clock.FastForwardAsync(6000);
        await Expect(page.Locator("#permissions")).ToBeHiddenAsync();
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
    [InlineData(404, "permission_not_found", "too late to block")]
    [InlineData(409, "already_answered", "too late to block")]
    [InlineData(401, "unauthorized", "Answer access expired")]
    public async Task Refused_block_explains_the_failure_and_removes_the_control(int status, string code, string expected)
    {
        var project = await board.SeedProjectAsync("race-" + status);
        var access = await new ProjectSeed(board, project).AnswerAccessAsync();
        var id = await DecideAsync(project, "approve");
        var page = await board.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.RouteAsync($"**/permissions/{id}/answer", route => route.FulfillAsync(new()
        {
            Status = status, Json = new { code, message = "It is too late to block: the action was already allowed." },
        }));
        await page.GotoAsync(access.Url);
        var button = page.GetByTestId($"undo-{id}").GetByRole(AriaRole.Button);
        await button.ClickAsync();
        await Expect(page.Locator("#permissions output")).ToContainTextAsync(expected);
        await Expect(button).ToHaveCountAsync(0);
        await page.Clock.FastForwardAsync(6000);
        if (status == 401) await Expect(page.Locator("#permissions output")).ToContainTextAsync(expected);
        else await Expect(page.Locator("#permissions")).ToBeHiddenAsync();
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
