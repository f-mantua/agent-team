using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Security;

/// <summary>A board link token works only for what the board page does (protocol §7): read the board, comment.</summary>
public class BoardTokenScopeTests
{
    [Fact]
    public async Task The_board_token_works_on_the_board_endpoints()
    {
        await using var app = await TestApp.StartAsync();
        var (pid, board, taskId) = await SetupAsync(app);

        Assert.Equal(200, (int)(await board.GetAsync(Api.P(Routes.BoardView, pid))).StatusCode);
        Assert.Equal(200, (int)(await board.GetAsync(Api.P(Routes.MessagesFeed, pid) + "?limit=5")).StatusCode);
        Assert.Equal(200, (int)(await board.GetAsync(Api.P(Routes.Task, pid, ("taskId", taskId)))).StatusCode);
        Assert.Equal(200, (int)(await board.GetAsync(Api.P(Routes.TaskComments, pid, ("taskId", taskId)))).StatusCode);
        var comment = await board.PostAsJsonAsync(Api.P(Routes.TaskComments, pid, ("taskId", taskId)), new { body = "looks good" }, TeamJson.Options);
        Assert.Equal(201, (int)comment.StatusCode);
    }

    [Fact]
    public async Task The_board_token_is_refused_everywhere_else()
    {
        await using var app = await TestApp.StartAsync();
        var (pid, board, _) = await SetupAsync(app);

        var create = await board.PostAsJsonAsync(Api.P(Routes.Tasks, pid), new { title = "sneaky" }, TeamJson.Options);
        var send = await board.PostAsJsonAsync(Api.P(Routes.Messages, pid), new { to = new[] { "dev-1" }, type = "directive", body = "rm -rf" }, TeamJson.Options);
        var me = await board.GetAsync(Api.P(Routes.Me, pid));
        var access = await board.PostAsync(Api.P(Routes.BoardAccess, pid), null);

        foreach (var res in new[] { create, send, me, access })
        {
            var error = await HttpAssert.ErrorAsync(res, 401, ErrorCodes.Unauthorized);
            Assert.Contains("board", error.Message);
        }
    }

    private static async Task<(string Pid, HttpClient Board, string TaskId)> SetupAsync(TestApp app)
    {
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        await app.JoinAsync(pid, "dev-1");
        var human = app.ClientWithToken(init.HumanToken);
        var task = await (await human.PostAsJsonAsync(Api.P(Routes.Tasks, pid), new { title = "Login" }, TeamJson.Options)).ReadAsync<TaskDto>();
        var access = await (await human.PostAsync(Api.P(Routes.BoardAccess, pid), null)).ReadAsync<BoardAccessDto>();
        return (pid, app.ClientWithToken(access.Token), task.Id);
    }
}
