using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Rest;

/// <summary>
/// Long waits (wait, ask) end immediately when the server shuts down, with server_unreachable:
/// the client knows it can retry them (SC-003).
/// </summary>
internal static class Shutdown
{
    public static async Task<T> GuardAsync<T>(IHostApplicationLifetime lifetime, CancellationToken requestAborted,
        Func<CancellationToken, Task<T>> work)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, lifetime.ApplicationStopping);
        try
        {
            return await work(linked.Token);
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested && !requestAborted.IsCancellationRequested)
        {
            throw TeamException.Of(ErrorCodes.ServerUnreachable, "The server is shutting down: run the command again when it is back up.");
        }
    }
}
