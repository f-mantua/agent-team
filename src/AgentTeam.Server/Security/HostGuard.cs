using System.Net;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Http;

namespace AgentTeam.Server.Security;

/// <summary>
/// Protection against DNS rebinding and cross-site requests (protocol §7b): a request must be addressed to a loopback
/// host or to the address the server was started on, and a request that carries an <c>Origin</c> (a browser) must come
/// from the server's own origin. Agents' CLIs and MCP clients send no Origin; the board page is same-origin.
/// </summary>
public sealed class HostGuard(RequestDelegate next, ServerOptions options)
{
    private readonly string? configuredHost = IsWildcard(options.Host) || IsLoopback(options.Host) ? null : options.Host;

    public async Task InvokeAsync(HttpContext context)
    {
        var host = context.Request.Host;
        var localProbe = options.LocalCompose && context.Request.Path == Routes.Health &&
            context.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) &&
            host.Value == $"127.0.0.1:{options.Port}";
        if (options.Network ? !context.Request.IsHttps || (!localProbe &&
            !string.Equals(host.Value, options.Origin!.Authority, StringComparison.OrdinalIgnoreCase))
            : !host.HasValue || !IsAllowed(host.Host))
        {
            throw TeamException.Of(ErrorCodes.ForbiddenOrigin,
                $"Requests addressed to '{host.Value}' are not accepted: use {options.Url}.");
        }
        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, $"{context.Request.Scheme}://{host.Value}", StringComparison.OrdinalIgnoreCase))
        {
            throw TeamException.Of(ErrorCodes.ForbiddenOrigin, $"Requests from the web origin '{origin}' are not accepted.");
        }
        await next(context);
    }

    private bool IsAllowed(string host) =>
        IsLoopback(host) || (configuredHost is not null && string.Equals(Unbracket(host), configuredHost, StringComparison.OrdinalIgnoreCase));

    internal static bool IsLoopback(string host)
    {
        var bare = Unbracket(host);
        return string.Equals(bare, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(bare, out var ip) && IPAddress.IsLoopback(ip) && (bare.Contains(':', StringComparison.Ordinal) || bare.Count(c => c == '.') == 3));
    }

    private static bool IsWildcard(string host) => host is "0.0.0.0" or "::" or "[::]";

    private static string Unbracket(string host) => host.StartsWith('[') && host.EndsWith(']') ? host[1..^1] : host;
}
