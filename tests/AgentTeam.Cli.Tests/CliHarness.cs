using System.Net.Http.Json;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;

namespace AgentTeam.Cli.Tests;

public sealed record CliResult(int ExitCode, string Out, string Error);

/// <summary>Temporary folders for the project and home: deleted on Dispose.</summary>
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

/// <summary>In-process server (TestServer, in-memory store) + CLI run in-process with an injected environment.</summary>
public sealed class CliHarness : IAsyncDisposable
{
    private readonly WebApplication app;

    private CliHarness(WebApplication app, AgentTeam.TestSupport.InMemoryTeamStore store, TempDirs dirs)
    {
        Dirs = dirs;
        this.app = app;
        Store = store;
        Handler = app.GetTestServer().CreateHandler();
    }

    public TempDirs Dirs { get; }

    /// <summary>The server's store, to set up data the API no longer accepts (e.g. written by an older version).</summary>
    public AgentTeam.TestSupport.InMemoryTeamStore Store { get; }
    public HttpMessageHandler Handler { get; }
    public Dictionary<string, string?> Variables { get; } = [];
    public TimeSpan MaxWaitPerCall { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Urls the CLI asked to open in the browser (tests never open a real browser).</summary>
    public List<string> OpenedUrls { get; } = [];

    /// <summary>What the fake browser opener reports (false: opening failed).</summary>
    public bool BrowserOpens { get; set; } = true;

    public static async Task<CliHarness> StartAsync(int messagesPerMinute = 60)
    {
        var store = new AgentTeam.TestSupport.InMemoryTeamStore();
        var dirs = new TempDirs();
        var app = ServerHost.Build(new ServerOptions { MessagesPerMinute = messagesPerMinute, DataDir = dirs.DataDir, ConfigureWebHost = w => w.UseTestServer(), Store = () => store });
        await app.StartAsync();
        return new CliHarness(app, store, dirs);
    }

    public CliEnvironment Environment(string? cwd = null) => new()
    {
        CurrentDirectory = cwd ?? Dirs.Project,
        UserHome = Dirs.Home,
        Variables = Variables,
        HttpHandler = Handler,
        MaxWaitPerCall = MaxWaitPerCall,
        OpenBrowser = url =>
        {
            lock (OpenedUrls)
            {
                OpenedUrls.Add(url);
            }
            return BrowserOpens;
        },
    };

    public Task<CliResult> RunAsync(params string[] args) => RunInAsync(Dirs.Project, args);

    public Task<CliResult> RunInAsync(string cwd, params string[] args) => Cli.RunAsync(Environment(cwd), args);

    /// <summary>Starts a command that keeps running (wait, ask, watch); its stdout can be read while it runs.</summary>
    public RunningCli Start(params string[] args) => Cli.Start(Environment(), args);

    /// <summary>`team init --name shop` in the project folder; fails the test if it does not succeed.</summary>
    public async Task<CliResult> InitAsync(string name = "shop")
    {
        var res = await RunAsync("init", "--name", name);
        Assert.True(res.ExitCode == 0, res.Error);
        return res;
    }

    /// <summary>Creates the project via REST and prepares `.team/config.json` and human's token, without going through `team init`.</summary>
    public async Task<string> SetupProjectAsync(string name = "shop", string? root = null)
    {
        using var http = new HttpClient(Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        http.DefaultRequestHeaders.Authorization = new("Bearer", File.ReadAllText(Path.Combine(Dirs.DataDir,"admin.token")));
        var res = await http.PostAsJsonAsync(Routes.Projects, new InitProjectRequest { Name = name }, TeamJson.Options);
        res.EnsureSuccessStatusCode();
        var init = (await res.Content.ReadFromJsonAsync<InitProjectResponse>(TeamJson.Options))!;
        new ProjectConfig { ProjectId = init.Project.Id, Name = init.Project.Name, Server = "http://127.0.0.1:5199" }
            .Save(root ?? Dirs.Project);
        new CredentialStore(Dirs.DataDir).Save(init.Project.Id, "human", init.HumanToken, "http://127.0.0.1:5199");
        return init.Project.Id;
    }

    public async Task JoinAsync(string name, string role = "dev", string? team = null)
    {
        string[] args = team is null ? ["join", name, "--role", role] : ["join", name, "--role", role, "--team", team];
        var result = await RunAsync("invite", name, "--role", role, "--team", team ?? "default");
        Assert.Equal(0, result.ExitCode);
        var res = await Cli.RunAsync(Environment() with { In = new StringReader(result.Out) }, [..args,"--invite-stdin"]);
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

    /// <summary>Deserializes the stdout of a command run with --json.</summary>
    public static T Json<T>(this CliResult res)
    {
        Assert.True(res.ExitCode == 0, $"exit {res.ExitCode}: {res.Error}{res.Out}");
        return System.Text.Json.JsonSerializer.Deserialize<T>(res.Out, TeamJson.Options)!;
    }

    /// <summary>Environment without an in-process server (real HttpMessageHandler).</summary>
    public static CliEnvironment Offline(TempDirs dirs, string? cwd = null) => new()
    {
        CurrentDirectory = cwd ?? dirs.Project,
        UserHome = dirs.Home,
        Variables = new Dictionary<string, string?>(),
        OpenBrowser = _ => false,
    };
}

/// <summary>A CLI command running in the background, with thread-safe readable stdout, and cancellable.</summary>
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

    /// <summary>Waits until stdout contains <paramref name="text"/>.</summary>
    public async Task WaitForOutputAsync(string text, int timeoutSeconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!Out.Contains(text, StringComparison.Ordinal))
        {
            if (Completion.IsCompleted)
            {
                var res = await Completion;
                Assert.Fail($"The command exited (exit {res.ExitCode}) without printing '{text}': {res.Error}{res.Out}");
            }
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for '{text}'. Output: {Out}");
            await Task.Delay(20);
        }
    }

    public void Dispose()
    {
        cts.Cancel();
        cts.Dispose();
    }
}

/// <summary>StringWriter readable while another thread writes to it.</summary>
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
