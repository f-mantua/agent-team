using AgentTeam.Contracts;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;
namespace AgentTeam.Board.Tests;
public class WriterRaceTests(BoardFixture board):IClassFixture<BoardFixture>
{
    [Fact]
    public async Task Directive_preview_must_identify_the_project_that_receives_it()
    {
        var a=await board.SeedProjectAsync("review-alpha",write:true);
        var b=await board.SeedProjectAsync("review-beta");
        await new ProjectSeed(board,a).JoinAsync("alice");
        await new ProjectSeed(board,b).JoinAsync("bea");
        var page=await board.NewPageAsync();
        await page.GotoAsync(a.AccessUrl+$"&p={b.Id}.{b.BoardToken}");
        var picker=page.GetByTestId("project-switcher");
        await Expect(picker).ToBeVisibleAsync();
        await picker.SelectOptionAsync(new SelectOptionValue {Label=b.Name});
        await Expect(page.GetByTestId("project-name")).ToHaveTextAsync(b.Name);
        var blocked=new TaskCompletionSource();
        var release=new TaskCompletionSource();
        await page.RouteAsync($"**/projects/{a.Id}/board/view",async route=>{
            blocked.TrySetResult();
            await release.Task;
            await route.ContinueAsync();
        });
        try
        {
            await picker.SelectOptionAsync(new SelectOptionValue {Label=a.Name});
            await blocked.Task.WaitAsync(TimeSpan.FromSeconds(4));
            // Alpha is selected but not loaded (the header still says Beta): nothing can be written yet.
            await Expect(page.GetByTestId("project-name")).ToHaveTextAsync(b.Name);
            await Expect(page.GetByTestId("preview")).ToBeHiddenAsync();
            await Expect(page.GetByTestId("send")).ToBeHiddenAsync();
            release.TrySetResult();
            await Expect(page.GetByTestId("project-name")).ToHaveTextAsync(a.Name);
            await Expect(page.GetByTestId("preview")).ToBeVisibleAsync();
            await page.GetByTestId("directive-to").Locator("summary").ClickAsync();
            // The choices are the members of the project that is loaded, never those of the one shown before.
            await Expect(page.GetByTestId("to-bea@default")).ToHaveCountAsync(0);
            await page.GetByTestId("to-alice@default").CheckAsync();
            await page.GetByTestId("directive-body").FillAsync("fixture");
            await page.GetByTestId("preview").ClickAsync();
            var shown=await page.GetByTestId("confirm").TextContentAsync();
            var observed=new TaskCompletionSource<string>();
            await page.RouteAsync("**/messages",async route=>{
                if(route.Request.Method=="POST"){observed.TrySetResult(new Uri(route.Request.Url).AbsolutePath); await route.FulfillAsync(new(){Status=204});}
                else await route.ContinueAsync();
            });
            await page.GetByTestId("send").ClickAsync();
            var destination=await observed.Task.WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Contains("/"+a.Id+"/messages",destination);
            Assert.Contains(a.Name,shown);
            Assert.Contains(a.Id,shown);
            Assert.DoesNotContain(b.Name,shown);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task Pending_comment_must_not_erase_a_different_tasks_draft()
    {
        var a=await board.SeedProjectAsync("review-comment",write:true);
        var seed=new ProjectSeed(board,a);
        await seed.CreateTaskAsync("one");
        await seed.CreateTaskAsync("two");
        var page=await board.OpenBoardAsync(a);
        var pending=new TaskCompletionSource();
        var release=new TaskCompletionSource();
        await page.RouteAsync("**/tasks/T-1/comments",async route=>{
            if(route.Request.Method=="POST"){
                pending.TrySetResult(); await release.Task;
            }
            await route.ContinueAsync();
        });
        var input=page.GetByTestId("comment-input");
        try {
            await page.GetByTestId("card-T-1").ClickAsync();
            await input.FillAsync("first");
            await page.GetByTestId("comment-send").ClickAsync();
            await pending.Task.WaitAsync(TimeSpan.FromSeconds(4));
            await page.GetByTestId("detail-close").ClickAsync();
            await page.GetByTestId("card-T-2").ClickAsync();
            await input.FillAsync("second");
        } finally {release.TrySetResult();}
        await Expect(page.GetByTestId("comment-send")).ToBeEnabledAsync();
        Assert.Equal("second",await input.InputValueAsync());
    }

}
