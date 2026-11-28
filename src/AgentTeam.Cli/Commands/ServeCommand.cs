using System.CommandLine;
using AgentTeam.Contracts;
using AgentTeam.Server;

namespace AgentTeam.Cli.Commands;

/// <summary>`team serve` (R12): avvia REST + MCP su 127.0.0.1 in primo piano, fino a Ctrl+C.</summary>
public static class ServeCommand
{
    public static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(2);

    public static Command Build(CommandFactory f)
    {
        var port = new Option<int>("--port") { Description = $"Porta su 127.0.0.1 (default {ServerOptions.DefaultPort})", DefaultValueFactory = _ => ServerOptions.DefaultPort };
        var dataDir = new Option<string?>("--data-dir") { Description = "Cartella dati dell'istanza (default AGENT_TEAM_HOME o ~/.agent-team)" };
        var command = f.Create("serve", "Avvia il server Agent Team (REST + MCP) in primo piano", async (ctx, ct) =>
        {
            var portValue = ctx.Parse.GetValue(port);
            if (portValue is < 1 or > 65535)
            {
                throw new CliException(ErrorCodes.ValidationError, $"Porta non valida: {portValue}. Usa un valore tra 1 e 65535.", new() { ["field"] = "port" });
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
                    throw new CliException(ErrorCodes.InternalError, $"Impossibile avviare il server sulla porta {portValue}: {ex.Message}");
                }
                ctx.Printer.Line($"Agent Team server in ascolto su http://127.0.0.1:{portValue} (dati: {dir}). Ctrl+C per fermarlo.");
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                }
                // I long-poll di `team wait` restano aperti fino a 60 s: dopo un breve periodo di grazia
                // Kestrel chiude le connessioni e i client terminano con server_unreachable (recuperabile).
                using var grace = new CancellationTokenSource(ShutdownGrace);
                await app.StopAsync(grace.Token);
            }
            ctx.Printer.Line("Server fermato.");
            return 0;
        });
        command.Add(port);
        command.Add(dataDir);
        return command;
    }
}
