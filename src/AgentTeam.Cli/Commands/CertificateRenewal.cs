using System.CommandLine;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

internal static class CertificateRenewal
{
    internal static X509Certificate2 Issue(RSA rsa, DateTimeOffset now)
    {
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(365));
    }

    internal static void CheckStartup(CommandContext ctx, X509Certificate2 cert, bool compose)
    {
        var now = ctx.Env.Time.GetUtcNow();
        if (Warning(cert, now, compose) is not { } warning) return;
        if (cert.NotAfter.ToUniversalTime() <= now.UtcDateTime)
            throw new CliException(ErrorCodes.ValidationError, warning);
        ctx.Env.Error.WriteLine($"warning: {warning}");
    }

    private static string? Warning(X509Certificate2 cert, DateTimeOffset now, bool compose)
    {
        var expiry = cert.NotAfter.ToUniversalTime();
        if (expiry > now.UtcDateTime.AddDays(30)) return null;
        var action = compose
            ? "Stop the server, run team admin renew-compose in the volume, restart and repeat team admin import-compose and browser trust."
            : "Renew the configured PEM certificate with its issuer and restart the server.";
        return $"TLS certificate {(expiry <= now.UtcDateTime ? "expired" : "expires")} {expiry:u}. {action}";
    }

    internal static string? CheckPin(CommandContext ctx)
    {
        var dir = ctx.Env.DataDirectory;
        try
        {
            if (!Uri.TryCreate(ctx.ServerUrl, UriKind.Absolute, out var origin) ||
                CertificatePin.Saved(dir, origin)?.Invoke() is not { } pem) return null;
            using var cert = X509Certificate2.CreateFromPem(pem);
            return Warning(cert, ctx.Env.Time.GetUtcNow(), true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or System.Text.Json.JsonException)
        {
            return "Cannot read the saved TLS certificate. Check the local deployment and repeat team admin import-compose.";
        }
    }

    internal static Command Build(CommandFactory factory)
    {
        var dataDir = new Option<string?>("--data-dir") { Description = "Stopped Compose server's data folder" };
        var command = factory.Create("renew-compose", "Renew the stopped local Compose server's TLS certificate", (ctx, _) =>
        {
            ctx.RefuseInsideAgentSession("admin renew-compose", "only the owner renews the server certificate");
            if (ctx.Agent != Identity.Human)
                throw new CliException(ErrorCodes.HumanOnly, "Only the human renews the server certificate.");
            var dir = Path.GetFullPath(ctx.Parse.GetValue(dataDir) ?? ctx.Env.DataDirectory, ctx.Env.CurrentDirectory);
            var path = Path.Combine(dir, "server.crt");
            var key = Path.Combine(dir, "server.key");
            if (!File.Exists(path) || !File.Exists(key) || new FileInfo(path).LinkTarget != null || new FileInfo(key).LinkTarget != null)
                throw new CliException(ErrorCodes.ValidationError, "Expected existing local Compose server.crt and server.key files.");
            using var alone = AdminCommand.Alone(dir);
            try
            {
                // Loading the pair checks that the key matches even if the old leaf has expired.
                using var old = X509Certificate2.CreateFromPemFile(path, key);
                using var rsa = old.GetRSAPrivateKey();
                if (rsa == null || old.Subject != "CN=127.0.0.1" || old.Issuer != old.Subject ||
                    !old.MatchesHostname("127.0.0.1", allowCommonName: false))
                    throw new CliException(ErrorCodes.ValidationError, "Expected the generated local Compose certificate.");
                using var renewed = Issue(rsa, ctx.Env.Time.GetUtcNow());
                var expiresAt = renewed.NotAfter.ToUniversalTime();
                // One atomic replacement keeps the pair usable across interruption. The leaf pin still changes.
                AdminCommand.WritePrivate(path, renewed.ExportCertificatePem());
                const string next = "Restart the server, repeat team admin import-compose --server <origin> and update browser trust.";
                ctx.Printer.Result(new { expiresAt, next }, () => ctx.Printer.Line($"TLS certificate renewed until {expiresAt:u}. {next}"));
                return Task.FromResult(0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                throw new CliException(ErrorCodes.ValidationError, "Cannot renew the local Compose certificate. Check the key pair and folder permissions.");
            }
        });
        command.Add(dataDir);
        return command;
    }
}
