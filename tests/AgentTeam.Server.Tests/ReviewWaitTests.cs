using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Tests.Mcp;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;

namespace AgentTeam.Server.Tests;
public class ReviewWaitTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Mcp_wait_must_not_return_post_revocation_message(bool post)
    {
        await using var a=await TestApp.StartAsync();
        var init=await a.InitProjectAsync();
        var p=init.Project.Id;
        using var owner=a.ClientWithToken(init.HumanToken);
        await using var client=await a.ConnectMcpAsync(p);
        await client.JoinMcpAsync("alice");
        var sessions=Api.P(NetworkRoutes.Sessions,p);
        var rows=await owner.GetFromJsonAsync<SessionDto[]>(sessions);
        var id=Assert.Single(rows!,s=>s.Agent=="alice").Id;
        var core=a.App.Services.GetRequiredService<TeamCore>();
        var wait=client.CallAsync(McpToolNames.WaitForMessages,new { timeoutSeconds=10 });
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while(core.Notifier.ActiveWaiters(p,"alice")==0) await Task.Delay(5,cts.Token);
        (await owner.DeleteAsync(sessions+"/"+id)).EnsureSuccessStatusCode();
        if(post) (await owner.PostJsonAsync(Api.P(Routes.Messages,p),new SendMessageRequest { To=["alice"], Type=MessageType.Info, Body="after" })).EnsureSuccessStatusCode();
        var result=await wait.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(result.IsError==true, "Wait succeeded after revoke");
    }

    [Fact]
    public async Task Renewal_preserves_id_invalidates_old_and_revoke_stops_new()
    {
        await using var a=await TestApp.StartAsync();
        var init=await a.InitProjectAsync();
        var p=init.Project.Id;
        using var owner=a.ClientWithToken(init.HumanToken);
        await using var client=await a.ConnectMcpAsync(p);
        var first=await client.JoinMcpAsync("alice");
        var sessions=Api.P(NetworkRoutes.Sessions,p);
        var rows=await owner.GetFromJsonAsync<SessionDto[]>(sessions);
        var id=Assert.Single(rows!,s=>s.Agent=="alice").Id;
        var next=(await client.CallAsync("renew_session")).Ok<RenewalDto>();
        var me=Api.P(Routes.Me,p);
        using var old=a.ClientWithToken(first.Token);
        using var current=a.ClientWithToken(next.Token);
        Assert.Equal(HttpStatusCode.Unauthorized,(await old.GetAsync(me)).StatusCode);
        Assert.True((await current.GetAsync(me)).IsSuccessStatusCode);
        (await owner.DeleteAsync(sessions+"/"+id)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Unauthorized,(await current.GetAsync(me)).StatusCode);
        Assert.True((await client.CallAsync(McpToolNames.WhoAmI)).IsError==true);
    }
    [Fact]
    public async Task Board_stream_stops_before_post_revocation_events()
    {
        await using var a=await TestApp.StartAsync();
        var init=await a.InitProjectAsync();
        var p=init.Project.Id;
        using var owner=a.ClientWithToken(init.HumanToken);
        var (agent,_) = await a.JoinAsync(p,"alice");
        using var sender=agent;
        var access=await (await owner.PostJsonAsync(Api.P(Routes.BoardAccess,p),new { answer=true })).ReadAsync<BoardAccessDto>();
        using var board=a.ClientWithToken(access.Token);
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var res=await board.GetAsync(Api.P(Routes.EventsStream,p)+"?type=handoff",HttpCompletionOption.ResponseHeadersRead,cts.Token);
        res.EnsureSuccessStatusCode();
        using var reader=new StreamReader(await res.Content.ReadAsStreamAsync(cts.Token));
        (await owner.DeleteAsync(Api.P(NetworkRoutes.Sessions,p)+"/"+access.SessionId)).EnsureSuccessStatusCode();
        (await sender.PostJsonAsync(Api.P(Routes.Messages,p),new SendMessageRequest { To=["human"], Type=MessageType.Handoff, Body="review-after" })).EnsureSuccessStatusCode();
        var body=await reader.ReadToEndAsync(cts.Token);
        Assert.DoesNotContain("review-after",body);
    }
}
