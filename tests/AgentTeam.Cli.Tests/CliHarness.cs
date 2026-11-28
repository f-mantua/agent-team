using System.Net.Http.Json;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace AgentTeam.Cli.Tests;

public sealed record CliResult(int ExitCode, string Out, string Error);

/// <summary>Cartelle temporanee per progetto e home: cancellate al Dispose.</summary>
public sealed class TempDirs : IDisposable
{
    public TempDirs()
    {
        Root = Directory.CreateTempSubdirectory("agent-team-cli-").FullName;
        Home = Directory.CreateDirectory(Path.Combine(Root, "home")).FullName;
        Project = Directory.CreateDirectory(Path.Combine(Root, "shop")).FullName;
    }

    public string Root { get; }
    public string Home { get; }
    public string Project { get; }

    public string DataDir => Path.Combine(Home, ".agent-team");

    public string NewDir(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Server in-process (TestServer, store in memoria) + CLI eseguita in-process con ambiente iniettato.</summary>
public sealed class CliHarness : IAsyncDisposable
{
    private readonly WebApplication app;

    private CliHarness(WebApplication app)
    {
        this.app = app;
        Handler = app.GetTestServer().CreateHandler();
    }

    public TempDirs Dirs { get; } = new();
    public HttpMessageHandler Handler { get; }
    public Dictionary<string, string?> Variables { get; } = [];
    public TimeSpan MaxWaitPerCall { get; set; } = TimeSpan.FromSeconds(60);

    public static async Task<CliHarness> StartAsync()
    {
        var app = ServerHost.Build(new ServerOptions { ConfigureWebHost = w => w.UseTestServer(), UseInMemoryStore = true });
        await app.StartAsync();
        return new CliHarness(app);
    }

    public CliEnvironment Environment(string? cwd = null) => new()
    {
        CurrentDirectory = cwd ?? Dirs.Project,
        UserHome = Dirs.Home,
        Variables = Variables,
        HttpHandler = Handler,
        MaxWaitPerCall = MaxWaitPerCall,
    };

    public Task<CliResult> RunAsync(params string[] args) => RunInAsync(Dirs.Project, args);

    public Task<CliResult> RunInAsync(string cwd, params string[] args) => Cli.RunAsync(Environment(cwd), args);

    /// <summary>`team init --name shop` nella cartella del progetto; fallisce il test se non riesce.</summary>
    public async Task<CliResult> InitAsync(string name = "shop")
    {
        var res = await RunAsync("init", "--name", name);
        Assert.True(res.ExitCode == 0, res.Error);
        return res;
    }

    /// <summary>Crea il progetto via REST e prepara `.team/config.json` e il token di human, senza passare da `team init`.</summary>
    public async Task<string> SetupProjectAsync(string name = "shop", string? root = null)
    {
        using var http = new HttpClient(Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        var res = await http.PostAsJsonAsync(Routes.Projects, new InitProjectRequest { Name = name }, TeamJson.Options);
        res.EnsureSuccessStatusCode();
        var init = (await res.Content.ReadFromJsonAsync<InitProjectResponse>(TeamJson.Options))!;
        new ProjectConfig { ProjectId = init.Project.Id, Name = init.Project.Name, Server = "http://127.0.0.1:5199" }
            .Save(root ?? Dirs.Project);
        new CredentialStore(Dirs.DataDir).Save(init.Project.Id, "human", init.HumanToken);
        return init.Project.Id;
    }

    public async Task JoinAsync(string name, string role = "dev", string? team = null)
    {
        string[] args = team is null ? ["join", name, "--role", role] : ["join", name, "--role", role, "--team", team];
        var res = await RunAsync(args);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    public async ValueTask DisposeAsync()
    {
        Handler.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        Dirs.Dispose();
    }
}

public static class Cli
{
    public static async Task<CliResult> RunAsync(CliEnvironment env, string[] args, CancellationToken ct = default)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await CliApp.RunAsync(args, env with { Out = output, Error = error }, ct);
        return new CliResult(exit, output.ToString(), error.ToString());
    }

    /// <summary>Deserializza lo stdout di un comando eseguito con --json.</summary>
    public static T Json<T>(this CliResult res)
    {
        Assert.True(res.ExitCode == 0, $"exit {res.ExitCode}: {res.Error}{res.Out}");
        return System.Text.Json.JsonSerializer.Deserialize<T>(res.Out, TeamJson.Options)!;
    }

    /// <summary>Ambiente senza server in-process (HttpMessageHandler reale).</summary>
    public static CliEnvironment Offline(TempDirs dirs, string? cwd = null) => new()
    {
        CurrentDirectory = cwd ?? dirs.Project,
        UserHome = dirs.Home,
        Variables = new Dictionary<string, string?>(),
    };
}
