using AgentTeam.Contracts;
using System.Net;
namespace AgentTeam.Server.Tests;

public sealed class BoardWriteTests
{
    [Fact]
    public async Task Grants_are_explicit_versioned_and_revocable()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var p = init.Project.Id;
        using var owner = app.ClientWithToken(init.HumanToken);
        var (agent, _) = await app.JoinAsync(p, "alice");
        using var alice = agent;
        var access = Api.P(Routes.BoardAccess, p);
        var grant = await (await owner.PostJsonAsync(access, new { write = true, answer = true })).ReadAsync<BoardAccessDto>();
        Assert.NotNull(grant.WriteToken);
        using var writer = app.ClientWithToken(grant.WriteToken);
        var tasks = Api.P(Routes.Tasks, p);
        Assert.Equal(HttpStatusCode.Forbidden, (await writer.PostJsonAsync(tasks, new { title = "blocked" })).StatusCode);
        writer.DefaultRequestHeaders.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, (await writer.GetAsync(Api.P(Routes.Me, p))).StatusCode);
        var task = await (await writer.PostJsonAsync(tasks, new { title = "phone" })).ReadAsync<TaskDto>();
        var path = tasks + "/" + task.Number;
        foreach (var token in new[] { grant.Token, grant.AnswerToken! })
        {
            using var restricted = app.ClientWithToken(token);
            restricted.DefaultRequestHeaders.Add("Origin", "http://localhost");
            Assert.Equal(HttpStatusCode.Unauthorized, (await restricted.PostJsonAsync(path + "/comments", new { body = "no" })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await writer.PostJsonAsync(path + "/assign", new { assignee = "alice" })).StatusCode);
        Task<HttpResponseMessage> Assign() => writer.PostJsonAsync(path + "/assign", new { assignee = "alice", expectedVersion = task.Version });
        var results = await Task.WhenAll(Assign(), Assign());
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        (await writer.PostJsonAsync(path + "/comments", new { body = "yes" })).EnsureSuccessStatusCode();
        (await owner.DeleteAsync(access)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized, (await writer.PostJsonAsync(tasks, new { title = "blocked" })).StatusCode);
    }
}
