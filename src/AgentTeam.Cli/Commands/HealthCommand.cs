using System.CommandLine;
using AgentTeam.Cli.Client;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team health` (specs/003): does a server answer? No token or project needed.</summary>
public static class HealthCommand
{
    public static Command Build(CommandFactory f) =>
        f.Create("health", "Check that an Agent Team server answers (server from --server, .team/config.json or the default)", async (ctx, ct) =>
        {
            var url = ctx.ServerUrl;
            HealthDto health;
            using (var api = ctx.Anonymous())
            {
                try
                {
                    health = await api.HealthAsync(ct);
                }
                catch (CliException ex) when (ex.Code == ErrorCodes.ServerUnreachable)
                {
                    throw new CliException(ErrorCodes.ServerUnreachable,
                        $"No Agent Team server answers at {url}. {ex.Message} {TeamApiClient.StartHint}", new() { ["server"] = url });
                }
            }
            ctx.Printer.Result(health, () =>
                ctx.Printer.Line($"{health.Status} · server {health.Version} · protocol {health.ProtocolVersion} · {url}"));
            return 0;
        });
}
