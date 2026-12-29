using System.CommandLine;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Contracts;
using AgentTeam.Server;

namespace AgentTeam.Cli.Commands;

/// <summary>`team serve` (R12, specs/003): runs REST + MCP in the foreground, until Ctrl+C. Loopback by default.</summary>
public static class ServeCommand
{
    /// <summary>Time allowed for serve to shut down after Ctrl+C/SIGTERM.</summary>
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);

    public static Command Build(CommandFactory f)
    {
        var local = new Option<bool>("--local-compose") { Description = "Generate and pin local Compose TLS material" };
        var network = new Option<bool>("--network") { Description = "Require HTTPS and the advertised origin" };
        var origin = new Option<string?>("--origin") { Description = "Advertised HTTPS origin" };
        var cert = new Option<string?>("--cert") { Description = "Server certificate PEM" };
        var key = new Option<string?>("--key") { Description = "Private key PEM" };
        var port = new Option<int>("--port") { Description = $"Port (default {ServerOptions.DefaultPort})", DefaultValueFactory = _ => ServerOptions.DefaultPort };
        var host = new Option<string>("--host")
        {
            Description = $"Address to listen on: an IP address or localhost (default {ServerOptions.DefaultHost}, this computer only)",
            DefaultValueFactory = _ => ServerOptions.DefaultHost,
        };
        var dataDir = new Option<string?>("--data-dir") { Description = "The instance's data folder (default AGENT_TEAM_HOME or ~/.agent-team)" };
        var command = f.Create("serve", "Start the Agent Team server (REST + MCP) in the foreground", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("serve", "only the human runs the server");
            var portValue = ctx.Parse.GetValue(port);
            if (portValue is < 1 or > 65535)
            {
                throw new CliException(ErrorCodes.ValidationError, $"Invalid port: {portValue}. Use a value between 1 and 65535.", new() { ["field"] = "port" });
            }
            var hostValue = ctx.Parse.GetValue(host)!.Trim();
            if (!IsLoopback(hostValue, out var valid) && !valid)
            {
                throw new CliException(ErrorCodes.ValidationError,
                    $"Invalid host: '{hostValue}'. Use an IP address (e.g. 127.0.0.1, 0.0.0.0, ::1) or localhost.", new() { ["field"] = "host" });
            }
            var dir = Path.GetFullPath(ctx.Parse.GetValue(dataDir) ?? ctx.Env.DataDirectory, ctx.Env.CurrentDirectory);
            EnsureWritable(dir);

            var compose = ctx.Parse.GetValue(local);
            var enabled = ctx.Parse.GetValue(network);
            if (!enabled && (compose || !IsLoopback(hostValue, out _) || ctx.Parse.GetValue(origin) != null ||
                ctx.Parse.GetValue(cert) != null || ctx.Parse.GetValue(key) != null))
                throw new CliException(ErrorCodes.ValidationError, "External listening requires --network, --origin and TLS.");
            if (enabled && (!Uri.TryCreate(ctx.Parse.GetValue(origin), UriKind.Absolute, out _) ||
                (!compose && (ctx.Parse.GetValue(cert) == null || ctx.Parse.GetValue(key) == null))))
                throw new CliException(ErrorCodes.ValidationError, "Supply --origin https://host:port, --cert and --key.");
            X509Certificate2? LoadCertificate()
            {
                if (!enabled) return null;
                try
                {
                    if (compose) return AdminCommand.ComposeCertificate(dir);
                    return X509Certificate2.CreateFromPemFile(ctx.Parse.GetValue(cert)!,ctx.Parse.GetValue(key)!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                {
                    throw new CliException(ErrorCodes.ValidationError, "Cannot load TLS certificate or private key.");
                }
            }
            using var certificate = LoadCertificate();
            if (certificate != null && CertificateRenewal.Warning(certificate, ctx.Env.Time.GetUtcNow(), compose) is { } warning)
            {
                if (certificate.NotAfter.ToUniversalTime() <= ctx.Env.Time.GetUtcNow().UtcDateTime)
                    throw new CliException(ErrorCodes.ValidationError, warning);
                ctx.Env.Error.WriteLine($"warning: {warning}");
            }
            if (compose && certificate != null)
            {
                var probe = Directory.CreateDirectory(Path.Combine(dir, "probe")).FullName;
                File.WriteAllText(Path.Combine(probe, "server.crt"), certificate.ExportCertificatePem());
                File.WriteAllText(Path.Combine(probe, "admin.origin"), $"https://127.0.0.1:{portValue}");
            }
            var options = new ServerOptions { Port = portValue, Host = hostValue, DataDir = dir, Network = enabled, LocalCompose = compose,
                Origin = enabled ? new Uri(ctx.Parse.GetValue(origin)!) : null, Certificate = certificate };
            Microsoft.AspNetCore.Builder.WebApplication app;
            try { app = ServerHost.Build(options); }
            catch (ArgumentException ex) { throw new CliException(ErrorCodes.ValidationError,ex.Message); }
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
                ctx.Printer.Line($"Agent Team server listening on {options.Url} (data: {dir}). Press Ctrl+C to stop it.");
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
        command.Add(local);
        command.Add(network);
        command.Add(origin);
        command.Add(cert);
        command.Add(key);
        command.Add(port);
        command.Add(host);
        command.Add(dataDir);
        return command;
    }

    /// <summary>True for localhost and loopback IPs; <paramref name="valid"/> says whether the value is an accepted address at all.</summary>
    private static bool IsLoopback(string host, out bool valid)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            valid = true;
            return true;
        }
        valid = IPAddress.TryParse(host, out var ip) && (host.Contains(':', StringComparison.Ordinal) || host.Count(c => c == '.') == 3);
        return valid && IPAddress.IsLoopback(ip!);
    }

    /// <summary>Creates the data folder and checks it can be written (a root-owned Docker bind mount, for example).</summary>
    private static void EnsureWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"The data folder {dir} is not writable by this user ({ex.Message}). Choose another one with --data-dir or fix its permissions.",
                new() { ["field"] = "data-dir" });
        }
    }
}
