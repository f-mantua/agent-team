using System.Text.RegularExpressions;
using AgentTeam.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.FileProviders;

namespace AgentTeam.Server.Board;

/// <summary>
/// Serves the web board embedded in the assembly (research.md R1): GET /board/{projectId} → index.html (no data inside,
/// the page fetches it with the token), GET /board/assets/{file} → css/js/svg. Strict security headers on everything
/// (research.md R8).
/// </summary>
public static partial class BoardStaticFiles
{
    private const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";

    private const string BoardViewPaths = Routes.BoardPage + "/{**view}";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.Ordinal)
    {
        [".js"] = "text/javascript",
        [".css"] = "text/css",
        [".svg"] = "image/svg+xml",
    };

    private static readonly IFileProvider Files = new ManifestEmbeddedFileProvider(typeof(BoardStaticFiles).Assembly, "Board/wwwroot");

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(Routes.BoardPage, (HttpContext http) => Serve(http, "index.html", "text/html"));
        // 007: the views live under the project (/kanban, /questions, /agents, /agents/{name}, /feed); the page's router
        // decides what to show, so every sub-path gets the same page. "/board/assets/…" is more specific and wins.
        app.MapGet(BoardViewPaths, (HttpContext http) => Serve(http, "index.html", "text/html"));
        app.MapGet(Routes.BoardAssets, (string file, HttpContext http) =>
            AssetName().IsMatch(file) && ContentTypes.TryGetValue(Path.GetExtension(file), out var type)
                ? Serve(http, file, type)
                : NotFound(http));
    }

    private static async Task Serve(HttpContext http, string file, string contentType)
    {
        var info = Files.GetFileInfo(file);
        if (!info.Exists)
        {
            await NotFound(http);
            return;
        }
        AddHeaders(http.Response);
        http.Response.ContentType = contentType + "; charset=utf-8";
        http.Response.ContentLength = info.Length;
        await using var stream = info.CreateReadStream();
        await stream.CopyToAsync(http.Response.Body, http.RequestAborted);
    }

    private static Task NotFound(HttpContext http)
    {
        AddHeaders(http.Response);
        http.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private static void AddHeaders(HttpResponse response)
    {
        response.Headers.ContentSecurityPolicy = Csp;
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers.CacheControl = "no-cache";
    }

    /// <summary>A plain file name: no folders, no dots other than the extension.</summary>
    [GeneratedRegex(@"^[a-z0-9-]+\.[a-z]+\z")]
    private static partial Regex AssetName();
}
