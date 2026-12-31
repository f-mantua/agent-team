using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

public sealed partial class QuestionsViewTests
{
    [Theory]
    [InlineData("q-quick-yes", "yes", false)]
    [InlineData("q-quick-no", "no", false)]
    [InlineData("q-yes", "yes", true)]
    [InlineData("q-no", "no", true)]
    public async Task Yes_and_no_send_only_the_selected_answer_and_remove_the_row(string button, string expected, bool permission)
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("p1", permission: permission), QuestionStub.Question("p2", body: "Edit: other"));
        var (page, project) = await OpenAsync(stub);

        await page.SetViewportSizeAsync(360, 740);
        await page.EmulateMediaAsync(new() { ColorScheme = expected == "yes" ? ColorScheme.Dark : ColorScheme.Light });
        var row = Row(page, "p1");
        var input = row.GetByTestId("q-input");
        if (permission) await Expect(input).ToHaveCountAsync(0);
        else
        {
            await input.FillAsync("yes, but after #51");
            await Expect(row.GetByTestId(button)).ToBeDisabledAsync();
            await Expect(input).ToHaveValueAsync("yes, but after #51");
            Assert.Empty(stub.Answers);
            await input.FillAsync("");
        }
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await row.GetByTestId(button).PressAsync("Enter");

        await Expect(Row(page, "p1")).ToHaveCountAsync(0, new() { Timeout = 2000 });
        await Expect(Row(page, "p2")).ToBeVisibleAsync();
        await Expect(page.GetByTestId("nav-questions-count")).ToHaveTextAsync("1");
        var answer = Assert.Single(stub.Answers);
        Assert.Equal("p1", answer.QuestionId);
        Assert.Equal($"Bearer {AnswerToken}", answer.Authorization); // the answer token, not the board token
        Assert.DoesNotContain(project.BoardToken, answer.Authorization, StringComparison.Ordinal);
        Assert.StartsWith("application/json", answer.ContentType, StringComparison.Ordinal);
        Assert.Equal(board.ServerUrl, answer.Origin);
        Assert.Equal(expected, System.Text.Json.JsonDocument.Parse(answer.Body!).RootElement.GetProperty("body").GetString());
    }

    [Theory]
    [InlineData(true, "q-yes")]
    [InlineData(true, "q-no")]
    [InlineData(false, "q-quick-yes")]
    [InlineData(false, "q-quick-no")]
    public async Task Repeated_click_cannot_answer_a_question_that_just_moved_up(bool permission, string button)
    {
        var stub = new QuestionStub();
        stub.Set(QuestionStub.Question("first", permission: permission), QuestionStub.Question("next", permission: permission));
        var (page, _) = await OpenAsync(stub);
        var first = Row(page, "first");
        var next = Row(page, "next");
        var box = (await first.GetByTestId(button).BoundingBoxAsync())!;
        Task Click() => page.Mouse.ClickAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await Click();
        await Expect(first).ToHaveCountAsync(0);
        await Click();
        await Expect(next.GetByTestId("q-error")).ToContainTextAsync("Questions moved");
        Assert.Equal("first", Assert.Single(stub.Answers).QuestionId);
        await Task.Delay(1050, TestContext.Current.CancellationToken);
        await next.GetByTestId(button).ClickAsync();
        await Expect(next).ToHaveCountAsync(0);
        Assert.Equal(["first", "next"], stub.Answers.Select(a => a.QuestionId));
    }
}
