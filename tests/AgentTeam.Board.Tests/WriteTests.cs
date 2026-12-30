using AgentTeam.Contracts;
using static Microsoft.Playwright.Assertions;
namespace AgentTeam.Board.Tests;

public sealed class WriteTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    [Fact]
    public async Task A_departed_owner_is_identified_until_reassigned_to_the_human()
    {
        var p = await board.SeedProjectAsync("left-owner", write: true);
        var seed = new ProjectSeed(board, p);
        using var alice = board.Http(await seed.JoinAsync("alice"));
        await seed.CreateTaskAsync("Reassign", "alice");
        (await alice.PostAsync(Routes.Fill(Routes.MeLeave, ("projectId", p.Id)), null)).EnsureSuccessStatusCode();
        var page = await board.OpenBoardAsync(p);
        await page.GetByTestId("card-T-1").ClickAsync();
        var select = page.GetByTestId("assign-name");
        await Expect(select).ToHaveValueAsync("alice");
        await Expect(select.Locator("option:checked")).ToContainTextAsync("alice · left");
        await select.SelectOptionAsync("human");
        await page.GetByTestId("assign").ClickAsync();
        await Expect(page.GetByTestId("detail-assignee")).ToHaveTextAsync("human");
        await Expect(select.Locator("option[value=alice]")).ToHaveCountAsync(0);
        await page.GetByTestId("detail-close").ClickAsync();
        await page.GetByTestId("card-T-1").ClickAsync();
        await Expect(select).ToHaveValueAsync("human");
    }

    [Fact]
    public async Task A_failed_initial_load_explains_the_retry_and_recovers_on_refresh()
    {
        var p = await board.SeedProjectAsync("retry-task", write: true);
        await new ProjectSeed(board, p).CreateTaskAsync("Retry me");
        var page = await board.OpenBoardAsync(p);
        var calls = 0;
        await page.RouteAsync("**/tasks/T-1", route => ++calls == 1
            ? route.FulfillAsync(new() { Status = 503, Body = "{}" })
            : route.ContinueAsync());
        await page.GetByTestId("card-T-1").ClickAsync();
        var error = page.GetByTestId("task-load-error");
        await Expect(error).ToContainTextAsync("next refresh");
        await Expect(page.GetByTestId("move")).ToBeDisabledAsync();
        await Expect(page.GetByTestId("assign")).ToBeEnabledAsync(new() { Timeout = 12000 });
        await Expect(error).ToBeHiddenAsync();
        await Expect(page.GetByTestId("detail-title")).ToContainTextAsync("Retry me");
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Assign_and_move_wait_for_the_task_and_stay_disabled_during_a_write()
    {
        var p = await board.SeedProjectAsync("delay", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.JoinAsync("alice");
        await seed.CreateTaskAsync("Delayed");
        var page = await board.OpenBoardAsync(p);
        var load = new TaskCompletionSource();
        var write = new TaskCompletionSource();
        await page.RouteAsync("**/tasks/T-1", async route =>
        {
            await load.Task;
            await route.ContinueAsync();
        });
        await page.RouteAsync("**/tasks/T-1/assign", async route =>
        {
            // Let the SSE update reach the drawer before the POST response.
            var response = await route.FetchAsync();
            await write.Task;
            await route.FulfillAsync(new() { Response = response });
        });
        var assign = page.GetByTestId("assign");
        var move = page.GetByTestId("move");
        try
        {
            await page.GetByTestId("card-T-1").ClickAsync();
            await Expect(assign).ToBeVisibleAsync();
            await Expect(assign).ToBeDisabledAsync();
            await Expect(move).ToBeDisabledAsync();
            load.TrySetResult();
            await Expect(move).ToBeEnabledAsync();
            await page.GetByTestId("assign-name").SelectOptionAsync("alice");
            await assign.ClickAsync();
            await Expect(page.GetByTestId("detail-assignee")).ToContainTextAsync("alice");
            await Expect(assign).ToBeDisabledAsync();
            await Expect(move).ToBeDisabledAsync();
            write.TrySetResult();
            await Expect(assign).ToBeEnabledAsync();
            await page.GetByTestId("move-state").SelectOptionAsync("doing");
            await move.ClickAsync();
            await Expect(page.GetByTestId("detail-status")).ToHaveTextAsync("doing");
        }
        finally
        {
            load.TrySetResult();
            write.TrySetResult();
        }
    }

    [Fact]
    public async Task Phone_can_choose_an_offline_agent_by_keyboard_and_keep_focus_across_refresh()
    {
        var p = await board.SeedProjectAsync("owners", write: true);
        var seed = new ProjectSeed(board, p);
        await seed.JoinAsync("bob", Roles.Tester);
        board.Time.Advance(TimeSpan.FromMinutes(11));
        await seed.JoinAsync("alice");
        await seed.CreateTaskAsync("Choose", "alice");
        var page = await board.OpenBoardAsync(p);
        await page.SetViewportSizeAsync(360, 740);
        await page.GetByTestId("card-T-1").ClickAsync();
        var select = page.GetByTestId("assign-name");
        await Expect(select).ToHaveValueAsync("alice");
        await Expect(select.Locator("option[value=bob]")).ToContainTextAsync("bob@default · tester · offline");
        await Expect(select.Locator("option:not([value=''])")).ToHaveCountAsync(3);
        await select.FocusAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await Expect(select).ToHaveValueAsync("bob");
        await seed.JoinAsync("charlie");
        await Expect(select.Locator("option[value=charlie]")).ToHaveCountAsync(1);
        await Expect(select).ToBeFocusedAsync();
        await Expect(select).ToHaveValueAsync("bob");
        Assert.True(await page.Locator(".detail-body").EvaluateAsync<bool>("el => el.scrollWidth <= el.clientWidth"));
        await page.Keyboard.PressAsync("Tab");
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByTestId("detail-assignee")).ToContainTextAsync("bob");
    }

    [Fact]
    public async Task Retrying_a_normal_message_delivers_once_to_each_agent_and_shows_info_in_the_feed()
    {
        var p = await board.SeedProjectAsync("normal", write: true);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        var bob = await seed.JoinAsync("bob");
        var page = await board.OpenBoardAsync(p);
        await page.SetViewportSizeAsync(360, 800);
        var mode = page.GetByTestId("message-kind");
        await Expect(mode).ToHaveValueAsync("info");
        await Expect(page.Locator("#writer")).ToContainTextAsync("uses tokens");
        await page.GetByTestId("directive-to").Locator("summary").ClickAsync();
        await page.GetByTestId("to-alice@default").CheckAsync();
        await page.GetByTestId("to-bob@default").CheckAsync();
        await page.GetByTestId("directive-body").FillAsync("When convenient");
        var preview = page.GetByTestId("preview");
        var send = page.GetByTestId("send");
        await preview.ClickAsync();
        await Expect(send).ToHaveTextAsync("Send message");
        await Expect(page.GetByTestId("confirm").Locator("p")).ToContainTextAsync("Message");
        var normal = await send.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor");
        await mode.PressAsync("ArrowDown");
        await Expect(send).ToBeHiddenAsync();
        await preview.ClickAsync();
        await Expect(send).ToHaveTextAsync("Send urgent directive");
        await Expect(page.GetByTestId("confirm").Locator("p")).ToContainTextAsync("Urgent directive");
        Assert.NotEqual(normal, await send.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor"));
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await mode.PressAsync("ArrowUp");
        await preview.ClickAsync();

        await page.RouteAsync("**/messages", async route =>
        {
            if (route.Request.Method != "POST") { await route.ContinueAsync(); return; }
            await route.FetchAsync();
            await route.AbortAsync();
        });
        await send.ClickAsync();
        await Expect(page.Locator("#writer output")).ToContainTextAsync("Could not confirm delivery");
        Assert.Single(await seed.InboxAsync(alice));
        await page.UnrouteAsync("**/messages");
        await preview.ClickAsync();
        await send.EvaluateAsync("el => { el.click(); el.click(); }");
        await Expect(page.Locator("#writer output")).ToHaveTextAsync("Sent");
        var message = Assert.Single(await seed.InboxAsync(alice));
        Assert.Equal(message.Id, Assert.Single(await seed.InboxAsync(bob)).Id);
        Assert.Equal(MessageType.Info, message.Type);
        Assert.Equal(Priority.Normal, message.Priority);
        var row = page.GetByTestId($"msg-{message.Id}");
        await Expect(row.GetByTestId("feed-type")).ToHaveTextAsync("info");
        await Expect(row.GetByTestId("feed-priority")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Writer_can_create_and_preview_directives_then_downgrade()
    {
        var p = await board.SeedProjectAsync("write", write: true);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        var page = await board.OpenBoardAsync(p);
        await page.GetByTestId("new-title").FillAsync("Mobile task", new() { Timeout = 3000 });
        await page.GetByTestId("new-submit").ClickAsync();
        await Expect(page.GetByTestId("card-T-1")).ToContainTextAsync("Mobile task");
        await page.GetByTestId("directive-to").Locator("summary").ClickAsync();
        await page.GetByTestId("to-alice@default").CheckAsync();
        await page.GetByTestId("message-kind").SelectOptionAsync("directive");
        await page.GetByTestId("directive-body").FillAsync("<b>plain text</b>");
        await page.GetByTestId("preview").ClickAsync();
        await Expect(page.GetByTestId("confirm")).ToContainTextAsync("<b>plain text</b>");
        await page.GetByTestId("cancel").ClickAsync();
        await Expect(page.GetByTestId("confirm")).ToBeHiddenAsync();
        Assert.Empty(await seed.InboxAsync(alice));
        await page.GetByTestId("preview").ClickAsync();
        await page.GetByTestId("send").ClickAsync();
        await Expect(page.GetByTestId("confirm")).ToBeHiddenAsync();
        var directive = Assert.Single(await seed.InboxAsync(alice));
        Assert.Equal(MessageType.Directive, directive.Type);
        Assert.Equal(Priority.Urgent, directive.Priority);
        await Expect(page.GetByTestId("message-kind")).ToHaveValueAsync("info");
        await page.GetByTestId("card-T-1").ClickAsync();
        await page.GetByTestId("assign-name").SelectOptionAsync("alice");
        await page.GetByTestId("assign").ClickAsync();
        await Expect(page.GetByTestId("detail-assignee")).ToContainTextAsync("alice");
        await page.GetByTestId("move-state").SelectOptionAsync("doing");
        await page.GetByTestId("move").ClickAsync();
        await Expect(page.GetByTestId("detail-status")).ToHaveTextAsync("doing");
        await page.GotoAsync(p.AccessUrl.Split('&')[0]);
        await Expect(page.GetByTestId("new-title")).ToBeHiddenAsync();
    }

    [Fact]
    public async Task Ten_double_submits_create_ten_tasks_and_a_second_viewer_sees_each()
    {
        var p = await board.SeedProjectAsync("pair", write: true);
        var first = await board.OpenBoardAsync(p);
        var other = await board.OpenBoardAsync(p);
        var submit = first.GetByTestId("new-submit");
        for (var i = 1; i <= 10; i++)
        {
            await first.GetByTestId("new-title").FillAsync($"Title {i}");
            await submit.EvaluateAsync("button => { button.click(); button.click(); }");
            await Expect(other.GetByTestId($"card-T-{i}")).ToContainTextAsync($"Title {i}", new() { Timeout = 2000 });
            await Expect(submit).ToBeEnabledAsync();
        }
        await Expect(other.Locator("[data-testid^='card-T-']")).ToHaveCountAsync(10);
    }

    [Fact]
    public async Task Stale_assignment_refreshes_the_winner_without_replaying()
    {
        var p = await board.SeedProjectAsync("stale", write: true);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        await seed.JoinAsync("bob");
        var task = await seed.CreateTaskAsync("Race");
        var page = await board.OpenBoardAsync(p);
        var attempts = 0;
        await page.RouteAsync("**/assign", async route =>
        {
            if (++attempts == 1) await seed.ClaimAsync(alice, task.Id);
            await route.ContinueAsync();
        });
        await page.GetByTestId("card-T-1").ClickAsync();
        await Expect(page.GetByTestId("detail-status")).ToHaveTextAsync("todo");
        await page.GetByTestId("assign-name").SelectOptionAsync("bob");
        await page.GetByTestId("assign").ClickAsync();
        await Expect(page.GetByTestId("comment-error")).ToContainTextAsync("Task changed");
        await Expect(page.GetByTestId("detail-assignee")).ToContainTextAsync("alice");
        Assert.Equal(1, attempts);
    }
}
