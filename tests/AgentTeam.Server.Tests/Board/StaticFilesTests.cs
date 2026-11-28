using System.Text.RegularExpressions;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Board;

/// <summary>The embedded board page and assets ("Static board" in specs/002-web-board/contracts/rest-api.md).</summary>
public partial class StaticFilesTests
{
    private const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'";

    private static string Page(string projectId) => Routes.Fill(Routes.BoardPage, ("projectId", projectId));

    private static string Asset(string file) => Routes.Fill(Routes.BoardAssets, ("file", file));

    private static void AssertBoardHeaders(HttpResponseMessage res)
    {
        Assert.Equal(Csp, res.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", res.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", res.Headers.GetValues("Referrer-Policy").Single());
        Assert.True(res.Headers.CacheControl?.NoCache, "Cache-Control: no-cache expected");
    }

    [Fact]
    public async Task Page_is_html_without_project_data_and_needs_no_token()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync("secret-shop");

        var res = await app.Client.GetAsync(Page(init.Project.Id));

        Assert.Equal(200, (int)res.StatusCode);
        Assert.Equal("text/html", res.Content.Headers.ContentType?.MediaType);
        AssertBoardHeaders(res);
        var html = await res.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret-shop", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(init.HumanToken, html, StringComparison.Ordinal);
        // Same page for any project id: the data comes later, with the token.
        Assert.Equal(html, await app.Client.GetStringAsync(Page("01JDQ000000000000000000099")));
    }

    [Fact]
    public async Task Page_has_no_inline_scripts_or_styles()
    {
        await using var app = await TestApp.StartAsync();

        var html = await app.Client.GetStringAsync(Page("p"));

        Assert.DoesNotMatch(InlineScript(), html);
        Assert.DoesNotContain("<style", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(StyleAttribute(), html);
        Assert.DoesNotMatch(EventHandlerAttribute(), html);
    }

    [Fact]
    public async Task Every_asset_referenced_by_the_page_is_served()
    {
        await using var app = await TestApp.StartAsync();
        var html = await app.Client.GetStringAsync(Page("p"));

        var refs = AssetReference().Matches(html).Select(m => m.Groups[1].Value).ToList();

        Assert.Contains("/board/assets/board.js", refs);
        Assert.Contains("/board/assets/board.css", refs);
        foreach (var path in refs)
        {
            var res = await app.Client.GetAsync(path);
            Assert.True(res.IsSuccessStatusCode, path);
        }
    }

    [Theory]
    [InlineData("board.js", "text/javascript")]
    [InlineData("api.js", "text/javascript")]
    [InlineData("sse.js", "text/javascript")]
    [InlineData("board.css", "text/css")]
    public async Task Assets_are_served_with_their_content_type_and_board_headers(string file, string contentType)
    {
        await using var app = await TestApp.StartAsync();

        var res = await app.Client.GetAsync(Asset(file));

        Assert.Equal(200, (int)res.StatusCode);
        Assert.Equal(contentType, res.Content.Headers.ContentType?.MediaType);
        AssertBoardHeaders(res);
        Assert.NotEmpty(await res.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("nope.js")]
    [InlineData("..%2F..%2Fappsettings.json")]
    [InlineData("%2E%2E%2Findex.html")]
    public async Task Unknown_assets_are_404(string file)
    {
        await using var app = await TestApp.StartAsync();

        var res = await app.Client.GetAsync("/board/assets/" + file);

        Assert.Equal(404, (int)res.StatusCode);
    }

    [GeneratedRegex(@"<script(?![^>]*\bsrc=)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex InlineScript();

    [GeneratedRegex(@"\sstyle\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex StyleAttribute();

    [GeneratedRegex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex EventHandlerAttribute();

    [GeneratedRegex(@"(?:src|href)=""(/board/assets/[^""]+)""")]
    private static partial Regex AssetReference();
}
