using AgentTeam.Contracts;
using System.Net;
namespace AgentTeam.E2E.Tests;
public class AdminRenewalTests
{
    [Fact]
    public async Task Valid_admin_renewal_survives_server_restart_with_a_separate_data_dir()
    {
        await using var h=await E2EHarness.StartAsync();
        var result=await h.TeamAsync(h.Root,"--server",h.ServerUrl,"renew","--admin");
        Assert.True(result.ExitCode==0,result.Error);
        var clientDir=Path.Combine(h.Home,".agent-team");
        var renewed=File.ReadAllText(Path.Combine(clientDir,"admin.token"));
        using var owner=h.Http(renewed);
        Assert.Equal(HttpStatusCode.OK,(await owner.GetAsync(Routes.Projects)).StatusCode);
        await h.StopServerAsync();
        await h.StartServerAsync();
        using var after=h.Http(renewed);
        Assert.Equal(HttpStatusCode.OK,(await after.GetAsync(Routes.Projects)).StatusCode);
    }
}
