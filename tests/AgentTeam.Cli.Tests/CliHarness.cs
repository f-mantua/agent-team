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

    /// <summary>Avvia un comando che resta in esecuzione (wait, ask, watch); lo stdout si legge mentre gira.</summary>
    public RunningCli Start(params string[] args) => Cli.Start(Environment(), args);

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

    public static RunningCli Start(CliEnvironment env, string[] args) => new(env, args);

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

/// <summary>Comando CLI in esecuzione in background, con stdout leggibile in modo thread-safe e cancellabile.</summary>
public sealed class RunningCli : IDisposable
{
    private readonly LockedStringWriter output = new();
    private readonly LockedStringWriter error = new();
    private readonly CancellationTokenSource cts = new();

    public RunningCli(CliEnvironment env, string[] args)
    {
        Completion = Task.Run(async () =>
        {
            var exit = await CliApp.RunAsync(args, env with { Out = output, Error = error }, cts.Token);
            return new CliResult(exit, output.ToString(), error.ToString());
        });
    }

    public Task<CliResult> Completion { get; }

    public string Out => output.ToString();

    public void Cancel() => cts.Cancel();

    /// <summary>Attende che lo stdout contenga <paramref name="text"/>.</summary>
    public async Task WaitForOutputAsync(string text, int timeoutSeconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!Out.Contains(text, StringComparison.Ordinal))
        {
            if (Completion.IsCompleted)
            {
                var res = await Completion;
                Assert.Fail($"Il comando è terminato (exit {res.ExitCode}) senza stampare '{text}': {res.Error}{res.Out}");
            }
            Assert.True(DateTime.UtcNow < deadline, $"Timeout in attesa di '{text}'. Output: {Out}");
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        cts.Dispose();
    }
}

/// <summary>StringWriter leggibile mentre un altro thread ci scrive.</summary>
public sealed class LockedStringWriter : StringWriter
{
    private readonly Lock gate = new();

    public override void Write(char value)
    {
        lock (gate)
        {
            base.Write(value);
        }
    }

    public override void Write(string? value)
    {
        lock (gate)
        {
            base.Write(value);
        }
    }

    public override void Write(char[] buffer, int index, int count)
    {
        lock (gate)
        {
            base.Write(buffer, index, count);
        }
    }

    public override void WriteLine(string? value)
    {
        lock (gate)
        {
            base.WriteLine(value);
        }
    }

    public override string ToString()
    {
        lock (gate)
        {
            return base.ToString();
        }
    }
}
