using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Security;

/// <summary>
/// DNS rebinding and cross-site requests (protocol §7b, specs/003 security review): the server answers only to
/// requests addressed to an allowed host, and browser requests only from its own origin.
/// </summary>
public class HostGuardTests
{
    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost:5199")]
    [InlineData("127.0.0.1:5199")]
    [InlineData("127.0.0.2:5199")]
    [InlineData("[::1]:5199")]
    [InlineData("LOCALHOST:5199")]
    public async Task Loopback_hosts_are_accepted(string host)
    {
        await using var app = await TestApp.StartAsync();

        var res = await SendAsync(app, host: host);

        Assert.Equal(200, (int)res.StatusCode);
    }

    [Theory]
    [InlineData("evil.example:5199")]
    [InlineData("evil.example")]
    [InlineData("localhost.evil.example")]
    [InlineData("192.168.1.10:5199")]
    public async Task Other_hosts_are_rejected_as_forbidden_origin(string host)
    {
        await using var app = await TestApp.StartAsync();

        var res = await SendAsync(app, host: host);

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.ForbiddenOrigin);
    }

    [Fact]
    public async Task The_configured_address_is_accepted_and_any_address_accepts_only_loopback()
    {
        await using var lan = await TestApp.StartAsync(host: "192.168.1.10");
        await using var any = await TestApp.StartAsync(host: "0.0.0.0");

        Assert.Equal(200, (int)(await SendAsync(lan, host: "192.168.1.10:5199")).StatusCode);
        Assert.Equal(200, (int)(await SendAsync(any, host: "127.0.0.1:5199")).StatusCode);
        Assert.Equal(403, (int)(await SendAsync(any, host: "0.0.0.0:5199")).StatusCode);
        Assert.Equal(403, (int)(await SendAsync(any, host: "attacker.example:5199")).StatusCode);
    }

    [Theory]
    [InlineData("http://localhost:5199", "localhost:5199")]
    [InlineData("http://127.0.0.1:5199", "127.0.0.1:5199")]
    public async Task A_browser_request_from_the_server_s_own_origin_is_accepted(string origin, string host)
    {
        await using var app = await TestApp.StartAsync();

        var res = await SendAsync(app, host: host, origin: origin);

        Assert.Equal(200, (int)res.StatusCode);
    }

    [Theory]
    [InlineData("http://evil.example")]
    [InlineData("http://localhost:3000")]
    [InlineData("https://localhost:5199")]
    [InlineData("null")]
    public async Task A_browser_request_from_another_origin_is_rejected(string origin)
    {
        await using var app = await TestApp.StartAsync();

        var res = await SendAsync(app, host: "localhost:5199", origin: origin, method: HttpMethod.Post, path: Routes.Projects);

        await HttpAssert.ErrorAsync(res, 403, ErrorCodes.ForbiddenOrigin);
    }

    [Fact]
    public async Task The_mcp_endpoint_is_guarded_too()
    {
        await using var app = await TestApp.StartAsync();
        var project = await app.InitProjectAsync();

        var res = await SendAsync(app, host: "evil.example:5199", method: HttpMethod.Post,
            path: Routes.Fill(Routes.Mcp, ("projectId", project.Project.Id)));

        Assert.Equal(403, (int)res.StatusCode);
    }

    private static Task<HttpResponseMessage> SendAsync(TestApp app, string host, string? origin = null,
        HttpMethod? method = null, string path = Routes.Health)
    {
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, path);
        request.Headers.Host = host;
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }
        if (request.Method == HttpMethod.Post)
        {
            request.Content = new StringContent("{\"name\":\"x\"}", System.Text.Encoding.UTF8, "application/json");
        }
        return app.Client.SendAsync(request);
    }
}
