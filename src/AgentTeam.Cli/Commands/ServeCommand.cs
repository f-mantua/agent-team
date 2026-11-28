using System.CommandLine;
using AgentTeam.Contracts;
using AgentTeam.Server;

namespace AgentTeam.Cli.Commands;

/// <summary>`team serve` (R12): runs REST + MCP on 127.0.0.1 in the foreground, until Ctrl+C.</summary>
public static class ServeCommand
{
    /// <summary>Time allowed for serve to shut down after Ctrl+C/SIGTERM.</summary>
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    public static Command Build(CommandFactory f)
    {
        var port = new Option<int>("--port") { Description = $"Port on 127.0.0.1 (default {ServerOptions.DefaultPort})", DefaultValueFactory = _ => ServerOptions.DefaultPort };
        var dataDir = new Option<string?>("--data-dir") { Description = "The instance's data folder (default AGENT_TEAM_HOME or ~/.agent-team)" };
        var command = f.Create("serve", "Start the Agent Team server (REST + MCP) in the foreground", async (ctx, ct) =>
        {
            var portValue = ctx.Parse.GetValue(port);
            if (portValue is < 1 or > 65535)
            {
                throw new CliException(ErrorCodes.ValidationError, $"Invalid port: {portValue}. Use a value between 1 and 65535.", new() { ["field"] = "port" });
            }
            var dir = Path.GetFullPath(ctx.Parse.GetValue(dataDir) ?? ctx.Env.DataDirectory, ctx.Env.CurrentDirectory);
            Directory.CreateDirectory(dir);

            var app = ServerHost.Build(new ServerOptions { Port = portValue, DataDir = dir });
            await using (app)
            {
                try
                {
                    await app.StartAsync(ct);
                }
                catch (IOException ex)
                {
                    throw new CliException(ErrorCodes.InternalError, $"Could not start the server on port {portValue}: {ex.Message}");
                }
                ctx.Printer.Line($"Agent Team server listening on http://127.0.0.1:{portValue} (data: {dir}). Press Ctrl+C to stop it.");
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                }
                // On shutdown the server itself interrupts long waits (wait/ask) with server_unreachable.
                await app.StopAsync(CancellationToken.None);
            }
            ctx.Printer.Line("Server stopped.");
            return 0;
        });
        command.Add(port);
        command.Add(dataDir);
        return command;
    }
}
