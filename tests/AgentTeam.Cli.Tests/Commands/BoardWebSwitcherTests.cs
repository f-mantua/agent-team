using System.Net;
using System.Net.Http.Headers;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.CommandsSwitcher;

/// <summary>
/// 006 T053 (contracts/board-switcher.md): `team board --web` adds one new board token per other known project on the
/// same origin, `#token=&lt;cur&gt;&amp;p=&lt;pid&gt;.&lt;token&gt;,…`; other servers are left out and counted; one project means no `p`.
/// </summary>
public sealed class BoardWebSwitcherTests : IAsyncLifetime
{
    const string Origin = "http://127.0.0.1:5199";

    CliHarness h = null!;

    public async ValueTask InitializeAsync() => h = await CliHarness.StartAsync();

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    KnownProjects Known() => new(h.Dirs.DataDir);

    /// <summary>A second project on the same server: created, human token saved and recorded as known.</summary>
    async Task<string> AddProjectAsync(string name, string server = Origin)
    {
        var root = h.Dirs.NewDir(name);
        var pid = await h.SetupProjectAsync(name, root);
        Known().Upsert(new ProjectConfig { ProjectId = pid, Name = name, Server = server }, root);
        return pid;
    }

    async Task<string> CurrentAsync()
    {
        var pid = await h.SetupProjectAsync();
        Known().Upsert(new ProjectConfig { ProjectId = pid, Name = "shop", Server = Origin }, h.Dirs.Project);
        return pid;
    }

    static (string Token, List<(string Pid, string Token)> Others) ParseFragment(string url)
    {
        var fragment = url[(url.IndexOf('#') + 1)..];
        var parts = fragment.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        var others = parts.TryGetValue("p", out var p)
            ? p.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('.', 2)).Select(e => (e[0], e[1])).ToList()
            : [];
        return (parts["token"], others);
    }

    async Task<HttpStatusCode> BoardViewStatusAsync(string pid, string token)
    {
        using var http = new HttpClient(h.Handler, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        using var req = new HttpRequestMessage(HttpMethod.Get, Routes.Fill(Routes.BoardView, ("projectId", pid)));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await http.SendAsync(req);
        return res.StatusCode;
    }

    [Fact]
    public async Task One_project_gives_the_same_link_as_before_without_p()
    {
        var pid = await CurrentAsync();

        var res = await h.RunAsync("board", "--web", "--no-open");

        Assert.True(res.ExitCode == 0, res.Error);
        var url = Assert.Single(res.Out.Split('\n'), l => l.Contains("/board/", StringComparison.Ordinal)).Split(' ')[^1].Trim();
        Assert.Matches($"^{Origin}/board/{pid}#token=[^&]+$", url);
        Assert.DoesNotContain("Switcher:", res.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Other_known_projects_on_the_same_origin_get_their_own_new_token()
    {
        var current = await CurrentAsync();
        var one = await AddProjectAsync("alpha");
        var two = await AddProjectAsync("beta");

        var access = (await h.RunAsync("board", "--web", "--no-open", "--json")).Json<BoardAccessDto>();

        Assert.StartsWith($"{Origin}/board/{current}#token={access.Token}&p=", access.Url, StringComparison.Ordinal);
        var (token, others) = ParseFragment(access.Url);
        Assert.Equal(access.Token, token);
        Assert.Equivalent(new[] { one, two }, others.Select(o => o.Pid));
        Assert.DoesNotContain(current, others.Select(o => o.Pid));
        foreach (var (pid, otherToken) in others)
        {
            Assert.NotEqual(token, otherToken);
            Assert.Equal(HttpStatusCode.OK, await BoardViewStatusAsync(pid, otherToken));
        }
        Assert.Equal(HttpStatusCode.OK, await BoardViewStatusAsync(current, token));
    }

    [Fact]
    public async Task A_token_is_only_valid_for_its_own_project()
    {
        await CurrentAsync();
        var other = await AddProjectAsync("alpha");

        var (token, others) = ParseFragment((await h.RunAsync("board", "--web", "--no-open", "--json")).Json<BoardAccessDto>().Url);

        // The server answers 401 to a valid board token of another project.
        Assert.Equal(HttpStatusCode.Unauthorized, await BoardViewStatusAsync(other, token));
        Assert.Equal(HttpStatusCode.OK, await BoardViewStatusAsync(other, Assert.Single(others).Token));
    }

    [Fact]
    public async Task Projects_on_other_servers_are_left_out_and_counted()
    {
        await CurrentAsync();
        var same = await AddProjectAsync("alpha");
        await AddProjectAsync("remote-1", "http://other-host:5199");
        await AddProjectAsync("remote-2", "http://other-host:5199");

        var res = await h.RunAsync("board", "--web", "--no-open");

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("Switcher: 1 projects (2 on other servers not included).", res.Out, StringComparison.Ordinal);
        var link = res.Out.Split('\n').Single(l => l.Contains("#token=", StringComparison.Ordinal)).Split(' ')[^1].Trim();
        Assert.Equal([same], ParseFragment(link).Others.Select(o => o.Pid));
    }

    [Fact]
    public async Task Only_projects_with_a_human_token_are_included()
    {
        await CurrentAsync();
        var kept = await AddProjectAsync("alpha");
        // Recorded as known, but this machine holds no human token for it (KnownProjects.List leaves it out).
        Known().Upsert(new ProjectConfig { ProjectId = "01NOHUMANTOKENPROJECT0000", Name = "beta", Server = Origin }, h.Dirs.NewDir("beta"));

        var (_, others) = ParseFragment((await h.RunAsync("board", "--web", "--no-open", "--json")).Json<BoardAccessDto>().Url);

        Assert.Equal([kept], others.Select(o => o.Pid));
    }

    [Fact]
    public async Task The_opened_url_carries_the_switcher_too()
    {
        await CurrentAsync();
        var other = await AddProjectAsync("alpha");

        var res = await h.RunAsync("board", "--web");

        Assert.True(res.ExitCode == 0, res.Error);
        var url = Assert.Single(h.OpenedUrls);
        Assert.Equal([other], ParseFragment(url).Others.Select(o => o.Pid));
    }
}
