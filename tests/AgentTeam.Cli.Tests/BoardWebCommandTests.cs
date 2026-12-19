using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class BoardWebCommandTests
{
    [Fact]
    public async Task Board_web_creates_a_link_prints_it_and_opens_it()
    {
        await using var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();

        var res = await h.RunAsync("board", "--web");

        Assert.True(res.ExitCode == 0, res.Error);
        var url = Assert.Single(h.OpenedUrls);
        Assert.Contains($"/board/{pid}#token=", url);
        Assert.Contains($"Board of project shop: {url}", res.Out);
        Assert.Contains("Opened in your browser. Revoke all board links with `team board --web --revoke`.", res.Out);
        Assert.Equal(HttpStatusCode.OK, await TokenStatusAsync(h, pid, url));
    }

    [Fact]
    public async Task Board_web_no_open_only_prints_the_link()
    {
        await using var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();

        var res = await h.RunAsync("board", "--web", "--no-open");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Empty(h.OpenedUrls);
        Assert.Contains($"Board of project shop: http://127.0.0.1:5199/board/{pid}#token=", res.Out);
        Assert.DoesNotContain("Opened in your browser", res.Out);
    }

    [Fact]
    public async Task Board_web_json_prints_the_board_access()
    {
        await using var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();

        var access = (await h.RunAsync("board", "--web", "--no-open", "--json")).Json<BoardAccessDto>();

        Assert.False(string.IsNullOrEmpty(access.Token));
        Assert.Equal($"http://127.0.0.1:5199/board/{pid}#token={access.Token}", access.Url);
    }

    [Fact]
    public async Task Browser_failure_still_prints_the_link_and_exits_0()
    {
        await using var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        h.BrowserOpens = false;

        var res = await h.RunAsync("board", "--web");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Single(h.OpenedUrls);
        Assert.Contains($"Board of project shop: http://127.0.0.1:5199/board/{pid}#token=", res.Out);
        Assert.DoesNotContain("Opened in your browser", res.Out);
        Assert.Contains("Could not open the browser", res.Out);
    }

    [Fact]
    public async Task Board_web_revoke_invalidates_every_link()
    {
        await using var h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        var first = (await h.RunAsync("board", "--web", "--no-open", "--json")).Json<BoardAccessDto>();
        var second = (await h.RunAsync("board", "--web", "--no-open", "--json")).Json<BoardAccessDto>();

        var res = await h.RunAsync("board", "--web", "--revoke");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("Revoked all board links and answer links of project shop.", res.Out);
        Assert.Empty(h.OpenedUrls);
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(h, pid, first.Url));
        Assert.Equal(HttpStatusCode.Unauthorized, await TokenStatusAsync(h, pid, second.Url));
        // The human's CLI session is unaffected.
        Assert.Equal(0, (await h.RunAsync("board")).ExitCode);
    }

    [Theory]
    [InlineData("board", "--web")]
    [InlineData("board", "--web", "--revoke")]
    public async Task Agents_get_human_only(params string[] args)
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");

        var res = await h.RunAsync(["--as", "dev-1", .. args]);
        var json = await h.RunAsync(["--as", "dev-1", .. args, "--json"]);

        Assert.Equal(3, res.ExitCode);
        Assert.Contains("error[human_only]", res.Error);
        Assert.Empty(h.OpenedUrls);
        Assert.Equal(ErrorCodes.HumanOnly, JsonSerializer.Deserialize<TeamErrorDto>(json.Out, TeamJson.Options)!.Code);
    }

    [Theory]
    [InlineData("--revoke")]
    [InlineData("--no-open")]
    public async Task Revoke_and_no_open_require_web(string option)
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("board", option);

        Assert.Equal(2, res.ExitCode);
        Assert.Contains("error[validation_error]", res.Error);
        Assert.Contains("--web", res.Error);
    }

    [Fact]
    public async Task Board_without_web_keeps_the_text_board()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.RunAsync("task", "add", "Implement login");

        var res = await h.RunAsync("board");

        Assert.Equal(0, res.ExitCode);
        Assert.Contains("T-1", res.Out);
        Assert.Contains("Implement login", res.Out);
        Assert.Empty(h.OpenedUrls);
    }

    // ---------- browser opener ----------

    [Theory]
    [InlineData(null, "Linux version 6.6.87.2-microsoft-standard-WSL2", BrowserPlatform.Wsl)]
    [InlineData("Ubuntu", "Linux version 6.8.0-generic", BrowserPlatform.Wsl)]
    [InlineData(null, "Linux version 6.8.0-generic", BrowserPlatform.Linux)]
    [InlineData(null, null, BrowserPlatform.Linux)]
    public void Linux_detects_wsl(string? distro, string? procVersion, BrowserPlatform expected)
    {
        var variables = new Dictionary<string, string?> { ["WSL_DISTRO_NAME"] = distro };

        Assert.Equal(expected, BrowserOpener.DetectLinux(variables, procVersion));
    }

    [Fact]
    public void Linux_uses_xdg_open()
    {
        var url = "http://127.0.0.1:5199/board/01M8#token=a&b";

        var commands = BrowserOpener.Commands(url, BrowserPlatform.Linux);

        var command = Assert.Single(commands);
        Assert.Equal("xdg-open", command.FileName);
        Assert.Equal([url], command.Arguments);
    }

    [Fact]
    public void Mac_uses_open()
    {
        var url = "http://127.0.0.1:5199/board/01M8#token=x";

        var command = Assert.Single(BrowserOpener.Commands(url, BrowserPlatform.MacOS));
        Assert.Equal("open", command.FileName);
        Assert.Equal([url], command.Arguments);
    }

    [Fact]
    public void Wsl_prefers_wslview_then_cmd_start_with_escaped_url()
    {
        var url = "http://127.0.0.1:5199/board/01M8#token=a&b^c";

        var commands = BrowserOpener.Commands(url, BrowserPlatform.Wsl);

        Assert.Equal(2, commands.Count);
        Assert.Equal("wslview", commands[0].FileName);
        Assert.Equal([url], commands[0].Arguments);
        Assert.Equal("cmd.exe", commands[1].FileName);
        Assert.Equal(["/c", "start", "\"\"", "http://127.0.0.1:5199/board/01M8#token=a^&b^^c"], commands[1].Arguments);
    }

    [Fact]
    public void Windows_uses_cmd_start_with_escaped_url()
    {
        var url = "http://127.0.0.1:5199/board/01M8#token=a&b";

        var command = Assert.Single(BrowserOpener.Commands(url, BrowserPlatform.Windows));

        Assert.Equal("cmd", command.FileName);
        Assert.Equal(["/c", "start", "\"\"", "http://127.0.0.1:5199/board/01M8#token=a^&b"], command.Arguments);
    }

    /// <summary>Status of an authenticated read made with the link's board token (401 once revoked).</summary>
    private static async Task<HttpStatusCode> TokenStatusAsync(CliHarness h, string pid, string url)
    {
        var token = url[(url.IndexOf("#token=", StringComparison.Ordinal) + "#token=".Length)..];
        using var http = new HttpClient(h.Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        using var req = new HttpRequestMessage(HttpMethod.Get, Routes.Fill(Routes.BoardView, ("projectId", pid)));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await http.SendAsync(req);
        return res.StatusCode;
    }
}

/// <summary>What `team board --web` hands to the system's opener (security review).</summary>
public class BoardLinkSafetyTests
{
    [Theory]
    [InlineData("http://127.0.0.1:5199/board/01PID#token=abc", true)]
    [InlineData("http://127.0.0.1:5199/board/01PID", true)]
    [InlineData("http://evil.example/board/01PID#token=abc", false)]
    [InlineData("http://127.0.0.1:6000/board/01PID#token=abc", false)]
    [InlineData("http://127.0.0.1:5199/board/OTHER#token=abc", false)]
    [InlineData("http://127.0.0.1:5199/board/01PID#token=a&calc.exe", true)]
    [InlineData("http://127.0.0.1:5199/board/01PID#token=a b", false)]
    [InlineData("http://127.0.0.1:5199/board/01PID#token=a\nb", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("not a url", false)]
    public void Only_a_link_to_the_project_board_on_the_same_server_is_opened(string url, bool safe) =>
        Assert.Equal(safe, AgentTeam.Cli.Commands.BoardWebCommand.IsSafeToOpen(url, "http://127.0.0.1:5199", "01PID"));
}
