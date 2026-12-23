using System.Net;
using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Tests;

public sealed class OriginTests
{
    private sealed class Capture : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }

    [Theory]
    [InlineData("https://other.invalid")]
    [InlineData("https://trusted.invalid:8080")]
    [InlineData("http://trusted.invalid")]
    public async Task Repository_cannot_redirect_a_legacy_bearer(string server)
    {
        using var dirs = new TempDirs();
        using var capture = new Capture();
        var config = new ProjectConfig { ProjectId = "p", Name = "shop", Server = "https://trusted.invalid" };
        new CredentialStore(dirs.DataDir).Save("p", "alice", "fixture");
        new KnownProjects(dirs.DataDir).Upsert(config, dirs.Project);
        (config with { Server = server }).Save(dirs.Project);
        var env = new CliEnvironment { CurrentDirectory = dirs.Project, UserHome = dirs.Home, HttpHandler = capture };
        Assert.NotEqual(0, await CliApp.RunAsync(["--as", "alice", "members"], env));
        Assert.Equal(0, capture.Requests);
    }
}
