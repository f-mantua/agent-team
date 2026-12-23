using System.Net;
using AgentTeam.Contracts;
using AgentTeam.Server.Tests.Mcp;
using Microsoft.AspNetCore.TestHost;

namespace AgentTeam.Server.Tests;

public sealed class AdmissionTests
{
    [Fact]
    public async Task Review004_sibling_invitation_cannot_recover_after_leave()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var sibling = await app.InviteAsync(pid,"alice","dev",null);
        var (agent,_) = await app.JoinAsync(pid,"alice");
        using (agent) (await agent.PostAsync(Api.P(Routes.MeLeave,pid), null)).EnsureSuccessStatusCode();
        var res = await app.Client.PostJsonAsync(Api.P(Routes.Join,pid), new { name="alice",role="dev",invitation=sibling });
        Assert.Equal(HttpStatusCode.Unauthorized,res.StatusCode);
    }

    [Fact]
    public async Task Review004_cross_project_bearer_is_unauthorized()
    {
        await using var app = await TestApp.StartAsync();
        var first = await app.InitProjectAsync("alpha");
        var second = await app.InitProjectAsync("beta");
        using var member = app.ClientWithToken(first.HumanToken);
        Assert.Equal(HttpStatusCode.Unauthorized,(await member.GetAsync(Api.P(Routes.Me,second.Project.Id))).StatusCode);
    }

    [Fact]
    public async Task Admin_required_and_v1_retired()
    {
        await using var app = await TestApp.StartAsync();
        using var anonymous = app.App.GetTestClient();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/v1/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v2/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostJsonAsync("/api/v2/projects", new { name = "shop" })).StatusCode);
        var project = await app.InitProjectAsync();
        using var member = app.ClientWithToken(project.HumanToken);
        Assert.False((await member.GetAsync(Routes.Projects)).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Invitation_is_bound_and_one_use_under_contention_and_resume_requires_matching_session()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        using var owner = app.ClientWithToken(init.HumanToken);
        using var anonymous = app.App.GetTestClient();
        var url = Api.P(Routes.Join, init.Project.Id);
        var issued = await owner.PostJsonAsync(Api.P(NetworkRoutes.Invitations, init.Project.Id), new InvitationRequest("alice","dev","default"));
        Assert.Equal(HttpStatusCode.Created, issued.StatusCode);
        var invitation = (await issued.ReadAsync<InvitationDto>()).Invitation;
        var request = new JoinRequest { Name = "alice", Role = "dev", Invitation = invitation };
        foreach (var bad in new[] { request with { Name = "bob" }, request with { Role = "lead" }, request with { Invitation = null } })
            Assert.False((await anonymous.PostJsonAsync(url, bad)).IsSuccessStatusCode);
        var responses = await Task.WhenAll(Enumerable.Range(0,20).Select(_ => anonymous.PostJsonAsync(url, request)));
        var joined = await Assert.Single(responses, r => r.IsSuccessStatusCode).ReadAsync<JoinResponse>();
        using var agent = app.ClientWithToken(joined.Token);
        var resume = request with { Invitation = null };
        Assert.False((await anonymous.PostJsonAsync(url, resume)).IsSuccessStatusCode);
        Assert.False((await owner.PostJsonAsync(url, resume)).IsSuccessStatusCode);
        Assert.True((await agent.PostJsonAsync(url, resume)).IsSuccessStatusCode);
        await using var mcp = await app.ConnectMcpAsync(init.Project.Id);
        (await mcp.CallAsync("join", request)).Error(ErrorCodes.Unauthorized);
    }
}
