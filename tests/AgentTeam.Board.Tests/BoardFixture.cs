using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using AgentTeam.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Playwright;

namespace AgentTeam.Board.Tests;

/// <summary>A seeded project and the human's board link to it.</summary>
public sealed record BoardProject(string Id, string Name, string HumanToken, string BoardToken, string AccessUrl);

/// <summary>
/// Browser test harness (research.md R9): the real server on a free 127.0.0.1 port with SQLite in a temporary folder,
/// plus headless Chromium. One instance per test class; every test seeds its own project.
/// <para>
/// AGENT_TEAM_BROWSER_TESTS: <c>skip</c> → browser tests are skipped without trying; <c>require</c> → a browser that
/// cannot start fails the tests; unset → try, and skip with the install hint if Chromium cannot start.
/// </para>
/// </summary>
public sealed class BoardFixture : IAsyncLifetime
{
    public const string ModeVariable = "AGENT_TEAM_BROWSER_TESTS";

    public const string InstallHint =
        "Install the browser with './scripts/check.sh --browser'; on Linux Chromium may also need system libraries: " +
        "'sudo apt install libxcomposite1 libxdamage1 libxrandr2' (or 'npx playwright install-deps chromium').";

    private readonly List<IBrowserContext> _contexts = [];
    private WebApplication? _app;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private string? _skipReason;

    public BoardFixture()
    {
        Root = Directory.CreateTempSubdirectory("agent-team-board-").FullName;
    }

    public string Root { get; }
    public int Port { get; private set; }
    public string ServerUrl => $"http://127.0.0.1:{Port}";

    /// <summary>The running server's services (e.g. the store, for bulk seeding in load tests).</summary>
    public IServiceProvider Services => _app?.Services ?? throw new InvalidOperationException("The server is not running.");

    /// <summary>The server's clock: real time plus an offset tests can only move forward (event ids stay ordered).</summary>
    public ShiftedTime Time { get; } = new();

    public async ValueTask InitializeAsync()
    {
        await StartServerAsync();
        await LaunchBrowserAsync();
    }

    /// <summary>Starts the server (again) on the same port and data folder.</summary>
    public async Task StartServerAsync()
    {
        _app = ServerHost.Build(new ServerOptions
        {
            MessagesPerMinute = 2000, // load fixture seeds 500 tasks with notifications
            Port = Port,
            DataDir = Directory.CreateDirectory(Path.Combine(Root, "data")).FullName,
            Time = Time,
        });
        // Let Kestrel bind port 0 atomically on first start. Reuse the assigned port on restart
        // so open browser pages reconnect to the same origin.
        await _app.StartAsync();
        Port = new Uri(_app.Urls.Single()).Port;
    }

    /// <summary>Stops the server; open pages lose their connection. Restart with <see cref="StartServerAsync"/>.</summary>
    public async Task StopServerAsync()
    {
        if (_app is null)
        {
            return;
        }
        await _app.StopAsync();
        await _app.DisposeAsync();
        _app = null;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private async Task LaunchBrowserAsync()
    {
        var mode = Environment.GetEnvironmentVariable(ModeVariable);
        if (string.Equals(mode, "skip", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = $"Browser tests disabled ({ModeVariable}=skip). Run './scripts/check.sh --browser' to run them. {InstallHint}";
            return;
        }
        try
        {
            _playwright = await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(new() { Headless = true });
        }
        catch (Exception e) when ((e is PlaywrightException or InvalidOperationException or IOException)
                                  && !string.Equals(mode, "require", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = $"Chromium could not be started: {FirstLine(e.Message)}. {InstallHint}";
            _playwright?.Dispose();
            _playwright = null;
        }
    }

    /// <summary>Skips the calling test (reported as skipped, never failed) when no browser is available.</summary>
    public void RequireBrowser()
    {
        if (_browser is null)
        {
            Assert.Skip(_skipReason ?? $"Chromium is not available. {InstallHint}");
        }
    }

    /// <summary>A fresh browser context (own sessionStorage) with one page.</summary>
    public async Task<IPage> NewPageAsync()
    {
        RequireBrowser();
        var context = await _browser!.NewContextAsync();
        _contexts.Add(context);
        return await context.NewPageAsync();
    }

    /// <summary>Opens the project's board link (token in the fragment) in a fresh context.</summary>
    public async Task<IPage> OpenBoardAsync(BoardProject project)
    {
        var page = await NewPageAsync();
        await page.GotoAsync(project.AccessUrl);
        return page;
    }

    /// <summary>team init over REST + a board link for the human (POST board/access).</summary>
    public async Task<BoardProject> SeedProjectAsync(string name = "shop", bool write = false)
    {
        using var admin = Http(File.ReadAllText(Path.Combine(Root, "data", "admin.token")));
        var initRes = await admin.PostAsJsonAsync(Routes.Projects, new InitProjectRequest { Name = name }, TeamJson.Options);
        initRes.EnsureSuccessStatusCode();
        var init = (await initRes.Content.ReadFromJsonAsync<InitProjectResponse>(TeamJson.Options))!;

        using var human = Http(init.HumanToken);
        var accessRes = await human.PostAsync(Routes.Fill(Routes.BoardAccess, ("projectId", init.Project.Id)), write ? JsonContent.Create(new { write }) : null);
        accessRes.EnsureSuccessStatusCode();
        var access = (await accessRes.Content.ReadFromJsonAsync<BoardAccessDto>(TeamJson.Options))!;
        return new BoardProject(init.Project.Id, name, init.HumanToken, access.Token, access.Url);
    }

    /// <summary>The board page of a project without any token in the url.</summary>
    public string PageUrl(string projectId) => ServerUrl + Routes.Fill(Routes.BoardPage, ("projectId", projectId));

    public HttpClient Http(string? token = null)
    {
        var http = new HttpClient { BaseAddress = new Uri(ServerUrl) };
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return http;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var context in _contexts)
        {
            await context.CloseAsync();
        }
        if (_browser is not null)
        {
            await _browser.CloseAsync();
        }
        _playwright?.Dispose();
        await StopServerAsync();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string FirstLine(string text) => text.Split('\n', 2)[0].Trim();

}

/// <summary>System time plus a forward-only offset, so tests can make agents look inactive (offline).</summary>
public sealed class ShiftedTime : TimeProvider
{
    private long _offsetTicks;

    public void Advance(TimeSpan by)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(by, TimeSpan.Zero);
        Interlocked.Add(ref _offsetTicks, by.Ticks);
    }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));
}
