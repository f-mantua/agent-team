using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using AgentTeam.Cli;
using AgentTeam.Contracts;
using AgentTeam.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;

namespace AgentTeam.E2E.Tests;

public sealed record Run(int ExitCode, string Out, string Error)
{
    public T Json<T>()
    {
        Assert.True(ExitCode == 0, $"exit {ExitCode}: {Error}{Out}");
        return JsonSerializer.Deserialize<T>(Out, TeamJson.Options)!;
    }
}

/// <summary>
/// Real stack: Kestrel server on 127.0.0.1 with SQLite in a temporary folder, and the `team` CLI
/// run in-process over real HTTP. The server can be stopped and restarted on the same data.
/// </summary>
public sealed class E2EHarness : IAsyncDisposable
{
    private int MessageLimit { get; init; }
    private WebApplication? _app;

    private E2EHarness()
    {
        Root = Directory.CreateTempSubdirectory("agent-team-e2e-").FullName;
        Home = Directory.CreateDirectory(Path.Combine(Root, "home")).FullName;
        DataDir = Directory.CreateDirectory(Path.Combine(Root, "data")).FullName;
        Port = FreePort();
    }

    public string Root { get; }
    public string Home { get; }
    public string DataDir { get; }
    public int Port { get; private set; }
    public string ServerUrl => $"http://127.0.0.1:{Port}";

    /// <summary>The running server's services (e.g. the store, for bulk seeding in load tests).</summary>
    public IServiceProvider Services => _app?.Services ?? throw new InvalidOperationException("The server is not running.");

    public static async Task<E2EHarness> StartAsync(int messagesPerMinute = 60)
    {
        var h = new E2EHarness { MessageLimit = messagesPerMinute };
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await h.StartServerAsync();
                return h;
            }
            catch (IOException e) when (e.InnerException is AddressInUseException && attempt < 5)
            {
                // FreePort releases the port before Kestrel binds it: another test or an outgoing
                // connection can take it in between. Nothing uses the port yet, so pick another.
                h.Port = FreePort();
            }
        }
    }

    public async Task StartServerAsync()
    {
        var app = ServerHost.Build(new ServerOptions { MessagesPerMinute = MessageLimit, Port = Port, DataDir = DataDir });
        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
        var ownerDir = Path.Combine(Home, ".agent-team");
        Directory.CreateDirectory(ownerDir);
        foreach (var file in new[] { "admin.token", "admin.origin" })
            if (File.Exists(Path.Combine(DataDir, file)))
                File.Copy(Path.Combine(DataDir, file), Path.Combine(ownerDir, file), true);
        _app = app;
    }

    public async Task StopServerAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
    }

    public string NewProjectDir(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>PATH of the `team` commands; none by default, so they find no program.</summary>
    public string? PathVariable { get; set; }

    public CliEnvironment Env(string cwd) => new()
    {
        CurrentDirectory = cwd,
        UserHome = Home,
        Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = Path.Combine(Home, ".agent-team"), ["PATH"] = PathVariable },
        MaxWaitPerCall = TimeSpan.FromSeconds(5),
    };

    public async Task<Run> TeamAsync(string cwd, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await CliApp.RunAsync(args, Env(cwd) with { Out = output, Error = error });
        return new Run(exit, output.ToString(), error.ToString());
    }

    /// <summary>team init + join of the agents given as (name, role).</summary>
    public async Task<string> InitProjectAsync(string dir, string name, params (string Name, string Role)[] agents)
    {
        var init = await TeamAsync(dir, "--server", ServerUrl, "init", "--name", name);
        Assert.True(init.ExitCode == 0, init.Error + init.Out);
        foreach (var (agent, role) in agents)
        {
            var invite = await TeamAsync(dir, "invite", agent, "--role", role);
            Assert.True(invite.ExitCode == 0, invite.Error);
            var env = Env(dir) with { In = new StringReader(invite.Out) };
            Assert.Equal(0, await CliApp.RunAsync(["join", agent, "--role", role, "--cli", "copilot", "--invite-stdin"], env));
        }
        var config = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, ".team", "config.json")));
        return config.RootElement.GetProperty("projectId").GetString()!;
    }

    public HttpClient Http(string? token = null)
    {
        var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }
        return http;
    }

    public string Token(string projectId, string agent)
    {
        return new AgentTeam.Cli.Config.CredentialStore(Path.Combine(Home, ".agent-team")).Get(projectId, agent, ServerUrl)!;
    }

    public static async Task<T> ReadAsync<T>(HttpResponseMessage res) => (await res.Content.ReadFromJsonAsync<T>(TeamJson.Options))!;

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        await StopServerAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
