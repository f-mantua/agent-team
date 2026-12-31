using AgentTeam.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentTeam.Server;

/// <summary>
/// 007: while the server runs, every <see cref="Interval"/> it tells the boards (question.closed, state expired) about
/// the questions to the human, and those between agents (012), whose expiresAt has passed. Uses the core's TimeProvider, so
/// tests drive it with a fake clock.
/// </summary>
public sealed partial class QuestionExpirySweep(TeamCore core, ILogger<QuestionExpirySweep> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, core.Time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await core.Questions.AnnounceExpiredAsync(stoppingToken);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The question expiry sweep failed; it tries again at the next tick. Failure type {ExceptionType}.")]
    private partial void SweepFailed(string exceptionType);
}
