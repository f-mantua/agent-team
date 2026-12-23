using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.Storage.Sqlite;

namespace AgentTeam.Cli.Commands;

public static class AdminCommand
{
    internal static X509Certificate2 ComposeCertificate(string dir)
    {
        FilePermissions.OwnerOnlyFolder(dir);
        var cert = Path.Combine(dir,"server.crt");
        var key = Path.Combine(dir,"server.key");
        if (!File.Exists(cert) && !File.Exists(key))
        {
            using var rsa = RSA.Create(3072);
            var request = new CertificateRequest("CN=127.0.0.1",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false,false,0,true));
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddDays(365));
            WritePrivate(key,rsa.ExportPkcs8PrivateKeyPem());
            WritePrivate(cert,generated.ExportCertificatePem());
        }
        return X509Certificate2.CreateFromPemFile(cert,key);
    }

    internal static void WritePrivate(string path, string value)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var output = new StreamWriter(temp,settings)) output.Write(value);
        File.Move(temp,path,true);
    }

    public static Command Build(CommandFactory factory)
    {
        var admin = new Command("admin","Owner provisioning");
        admin.Add(factory.Create("import-compose","Import this local Compose deployment's owner credential",async (ctx,ct) =>
        {
            ctx.RefuseInsideAgentSession("admin","only the owner can import credentials");
            if (ctx.Agent != Identity.Human || ctx.ExplicitServer == null ||
                new Uri(CredentialStore.Origin(ctx.ExplicitServer)) is not { Scheme: "https", Host: "127.0.0.1" } origin)
                throw new CliException(ErrorCodes.ValidationError,"Specify --server https://127.0.0.1:<published-port>.");
            async Task<string> ReadAsync(string file)
            {
                var info = new ProcessStartInfo("docker")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, WorkingDirectory = ctx.Env.CurrentDirectory,
                    ArgumentList = { "compose", "exec", "-T", "server", "cat", "/data/" + file }
                };
                using var process = Process.Start(info) ?? throw new IOException("Docker Compose unavailable.");
                var result = await process.StandardOutput.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);
                if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(result))
                    throw new CliException(ErrorCodes.ValidationError,"Cannot import local Compose data.");
                return result.Trim();
            }
            var pem = await ReadAsync("server.crt");
            using var cert = X509Certificate2.CreateFromPem(pem);
            if (!cert.MatchesHostname(origin.Host,allowCommonName:false))
                throw new CliException(ErrorCodes.ValidationError,"Certificate does not match local origin.");
            var secret = await ReadAsync("admin.token");
            var dir = ctx.Env.DataDirectory;
            FilePermissions.OwnerOnlyFolder(dir);
            new ComposeOwner(origin.GetLeftPart(UriPartial.Authority), pem, secret).Save(dir);
            ctx.Printer.Line("Imported local owner access. Trust the public certificate exported from /data/server.crt in your browser before opening the board.");
            return 0;
        }));
        admin.Add(BindCredentials(factory));
        return admin;
    }

    /// <summary>
    /// T-36 #20: the owner confirms which server the credentials saved before protocol v2 belong to. The origin comes only
    /// from --server, never from AGENT_TEAM_SERVER or the repository's configuration.
    /// </summary>
    private static Command BindCredentials(CommandFactory factory) =>
        factory.Create("bind-credentials", "After an upgrade: bind this project's saved credentials to the server you name (--server)", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("admin bind-credentials", "only the human confirms the server of saved credentials");
            if (ctx.Agent != Identity.Human)
                throw new CliException(ErrorCodes.HumanOnly, "Only the human confirms the server of saved credentials.");
            if (ctx.ExplicitServer is not { } server)
                throw new CliException(ErrorCodes.ValidationError, "Name the server with --server <origin>: it is never guessed.",
                    new() { ["field"] = "server" });
            var origin = CredentialStore.Origin(server);
            var (project, located) = LocalProject(ctx);
            var legacy = ctx.Credentials.Legacy(project);
            var human = legacy.GetValueOrDefault(Identity.Human) ?? ctx.Credentials.Get(project, Identity.Human, origin)
                ?? throw new CliException(ErrorCodes.Unauthorized,
                    "No saved human credential for this project. For lost access see `team admin reset-human --help`.");
            // A wrong origin would strand the credentials: the named server must know this project's human first.
            using (var api = TeamApiClient.Create(ctx.Env, origin, human))
            {
                await api.HealthAsync(ct);
                await api.SessionsAsync(project, ct);
            }
            var bound = ctx.Credentials.BindLegacy(project, origin);
            if (located is { } found)
            {
                var config = found.Config with { Server = origin, ProtocolVersion = Protocol.Version };
                config.Save(found.Root);
                InitCommand.MergeMcpJson(Path.Combine(found.Root, InitCommand.McpFileName),
                    $"{origin}{Routes.Fill(Routes.Mcp, ("projectId", project))}");
                located = (config, found.Root);
            }
            new KnownProjects(ctx.Env.DataDirectory, ctx.Env.Time).Rebind(project, origin, located);
            ctx.Printer.Result(new { project, server = origin, bound }, () =>
            {
                ctx.Printer.Line(bound.Count == 0 ? $"Nothing left to bind for project {project}."
                    : $"Bound to {origin}: {string.Join(", ", bound)}.");
                if (located != null)
                    ctx.Printer.Line($"Updated .team/config.json and {InitCommand.McpFileName}. Restart the agents that use MCP.");
            });
            return 0;
        });

    /// <summary>--project (an id, or a name recorded on this computer), otherwise the project of the current folder. No server is asked.</summary>
    private static (string Id, (ProjectConfig Config, string Root)? Located) LocalProject(CommandContext ctx)
    {
        var located = ctx.Located;
        if (ctx.ProjectOption?.Trim() is not { } wanted)
        {
            return located is { } here ? (here.Config.ProjectId, here)
                : throw new CliException(ErrorCodes.ProjectNotFound, "Run this in the project folder or use --project <id>.");
        }
        var named = new KnownProjects(ctx.Env.DataDirectory).List()
            .Where(p => p.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        var id = named.Length == 1 ? named[0].ProjectId : wanted;
        return (id, located?.Config.ProjectId == id ? located : null);
    }
}
