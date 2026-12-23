using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using AgentTeam.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace AgentTeam.Server.Tests;

/// <summary>In-process server (TestServer) with an in-memory store: one instance per test.</summary>
public sealed class TestApp : IAsyncDisposable
{
    private readonly string directory;

    private TestApp(WebApplication app, string dataDir)
    {
        directory = dataDir;
        App = app;
        Client = app.GetTestClient();
    }

    public HttpClient Admin => ClientWithToken(File.ReadAllText(Path.Combine(directory, "admin.token")));
    internal Dictionary<(string Project,string Agent),string> Tokens { get; } = [];

    internal async Task<string> InviteAsync(string project, string agent, string role, string? team)
    {
        using var owner = ClientWithToken(Tokens[(project,"human")]);
        var response = await owner.PostJsonAsync(Api.P(NetworkRoutes.Invitations, project),
            new InvitationRequest(agent.ToLowerInvariant(), role, team ?? "default"));
        response.EnsureSuccessStatusCode();
        return (await response.ReadAsync<InvitationDto>()).Invitation;
    }

    public WebApplication App { get; }
    public HttpClient Client { get; }

    public static async Task<TestApp> StartAsync(Action<WebApplication>? configure = null, string host = ServerOptions.DefaultHost,
        TimeProvider? time = null)
    {
        var dataDir = Directory.CreateTempSubdirectory("admission-").FullName;
        var app = ServerHost.Build(new ServerOptions
        {
            DataDir = dataDir,
            ConfigureWebHost = w => w.UseTestServer(),
            Store = () => new AgentTeam.TestSupport.InMemoryTeamStore(),
            Host = host,
            Time = time,
        });
        configure?.Invoke(app);
        await app.StartAsync();
        return new TestApp(app, dataDir);
    }

    public async Task<InitProjectResponse> InitProjectAsync(string name = "shop")
    {
        using var admin = ClientWithToken(File.ReadAllText(Path.Combine(directory, "admin.token")));
        var res = await admin.PostAsJsonAsync(Routes.Projects, new InitProjectRequest { Name = name }, TeamJson.Options);
        res.EnsureSuccessStatusCode();
        var result = await res.ReadAsync<InitProjectResponse>();
        Tokens[(result.Project.Id,"human")] = result.HumanToken;
        return result;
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
        Directory.Delete(directory, recursive: true);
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

public static class Api
{
    public static string P(string template, string projectId, params (string, string)[] more) =>
        Routes.Fill(template, [("projectId", projectId), .. more]);

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<T>(TeamJson.Options))!;

    public static Task<HttpResponseMessage> PostJsonAsync<T>(this HttpClient client, string url, T body) =>
        client.PostAsJsonAsync(url, body, TeamJson.Options);

    public static async Task<(HttpClient Client, JoinResponse Join)> JoinAsync(this TestApp app, string projectId, string name,
        string role = "dev", string? team = null)
    {
        var old = app.Tokens.GetValueOrDefault((projectId,name));
        var invitation = old == null ? await app.InviteAsync(projectId,name,role,team) : null;
        using var http = old == null ? app.App.GetTestClient() : app.ClientWithToken(old);
        var res = await http.PostJsonAsync(P(Routes.Join, projectId),
            new JoinRequest { Invitation = invitation, Name = name, Role = role, Team = team, CliKind = CliKind.Claude });
        res.EnsureSuccessStatusCode();
        var join = await res.ReadAsync<JoinResponse>();
        app.Tokens[(projectId,name)] = join.Token;
        return (app.ClientWithToken(join.Token), join);
    }
}
