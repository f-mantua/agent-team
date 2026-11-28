using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Rest;

/// <summary>
/// Le attese lunghe (wait, ask) terminano subito quando il server si arresta, con server_unreachable:
/// il client sa che può rilanciarle (SC-003).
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
            throw TeamException.Of(ErrorCodes.ServerUnreachable, "Il server si sta arrestando: rilancia il comando quando è di nuovo attivo.");
        }
    }
}
