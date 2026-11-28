using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using AgentTeam.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace AgentTeam.Server.Tests;

/// <summary>Server in-process (TestServer) con store in-memory: un'istanza per test.</summary>
public sealed class TestApp : IAsyncDisposable
{
    private TestApp(WebApplication app)
    {
        App = app;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }
    public HttpClient Client { get; }

    public static async Task<TestApp> StartAsync(Action<WebApplication>? configure = null)
    {
        var app = ServerHost.Build(new ServerOptions { ConfigureWebHost = w => w.UseTestServer(), UseInMemoryStore = true });
        configure?.Invoke(app);
        await app.StartAsync();
        return new TestApp(app);
    }

    public async Task<InitProjectResponse> InitProjectAsync(string name = "shop")
    {
        var res = await Client.PostAsJsonAsync(Routes.Projects, new InitProjectRequest { Name = name }, TeamJson.Options);
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<InitProjectResponse>(TeamJson.Options))!;
    }

    public HttpClient ClientWithToken(string token)
    {
        var client = App.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.StopAsync();
        await App.DisposeAsync();
    }
}

public static class HttpAssert
{
    public static async Task<TeamErrorDto> ErrorAsync(HttpResponseMessage res, int status, string code)
    {
        Assert.Equal(status, (int)res.StatusCode);
        Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        var error = (await res.Content.ReadFromJsonAsync<TeamErrorDto>(TeamJson.Options))!;
        Assert.Equal(code, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        return error;
    }
}
