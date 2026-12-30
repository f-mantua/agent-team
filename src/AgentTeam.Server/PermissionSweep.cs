using AgentTeam.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentTeam.Server;

/// <summary>
/// 010: while the server runs, every <see cref="Interval"/> it brings the open permission requests up to date: a silent or
/// absent lead hands over to the human, an agent that stopped waiting is denied. Uses the core's TimeProvider.
/// </summary>
public sealed partial class PermissionSweep(TeamCore core, ILogger<PermissionSweep> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, core.Time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await core.Permissions.SweepAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    SweepFailed(e.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The server is stopping.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The permission sweep failed for one or more requests; the others were handled, and it tries again at the next tick. Failure type {ExceptionType}.")]
    private partial void SweepFailed(string exceptionType);
}
