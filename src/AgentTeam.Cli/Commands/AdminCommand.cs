using System.CommandLine;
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
                var result = await ctx.Env.ComposeExec(ctx.Env.CurrentDirectory, ["cat", "/data/" + file], null, ct);
                if (string.IsNullOrWhiteSpace(result))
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
            var certificateFile = new ComposeOwner(origin.GetLeftPart(UriPartial.Authority), pem, secret).Save(dir);
            // Left by `team admin reset-human` in the container. Taken once: later the host's own copy is the current one.
            const string left = "/data/credentials.json";
            var recovered = await ctx.Env.ComposeExec(ctx.Env.CurrentDirectory, ["sh", "-c", "cat \"$1\" 2>/dev/null", "sh", left], null, ct);
            if (!string.IsNullOrWhiteSpace(recovered))
            {
                var (humans, otherOrigins, remaining) = CredentialStore.SplitHumanCredentials(recovered, ctx.ExplicitServer);
                if (otherOrigins)
                    ctx.Env.Error.WriteLine("warning: a human credential in the volume was reset for a different --server origin. " +
                        "Unmatched credentials stay in the volume. Check the published port and the --server used for reset-human.");
                foreach (var (project, token) in humans)
                {
                    ctx.Credentials.Save(project, Identity.Human, token, ctx.ExplicitServer);
                    ctx.Printer.Line($"Imported the reset human credential of project {project}.");
                }
                if (humans.Count > 0)
                {
                    // Replace only after receiving the complete file, with private permissions on the same volume.
                    const string replace = """
                        set -eu
                        tmp=$(mktemp "$2.XXXXXX")
                        trap 'rm -f "$tmp"' EXIT
                        cat > "$tmp"
                        test "$(wc -c < "$tmp")" -eq "$1"
                        mv -f "$tmp" "$2"
                        """;
                    string[] cleanup = remaining == null ? ["rm", left] :
                        ["sh", "-c", replace.ReplaceLineEndings("\n"), "sh", System.Text.Encoding.UTF8.GetByteCount(remaining).ToString(System.Globalization.CultureInfo.InvariantCulture), left];
                    if (await ctx.Env.ComposeExec(ctx.Env.CurrentDirectory, cleanup, remaining, ct) == null)
                        throw new CliException(ErrorCodes.InternalError,
                            $"Imported, but could not update {left}. Retry before renewing to avoid importing stale credentials.");
                }
            }
            ctx.Printer.Line("Imported local owner access. Trust the public certificate exported from /data/server.crt in your browser before opening the board.");
            ctx.Printer.Line("Agents started by `team up` trust it by themselves. For the MCP tools in a session you open yourself, set before starting it:");
            ctx.Printer.Line($"  Claude Code, Copilot CLI: {Runner.RunnerEnvironment.NodeCertificates}={certificateFile}");
            ctx.Printer.Line($"  Codex CLI: {Runner.RunnerEnvironment.CodexCertificates}={certificateFile}");
            return 0;
        }));
        admin.Add(BindCredentials(factory));
        admin.Add(ResetHuman(factory));
        return admin;
    }

    /// <summary>
    /// T-36 #21: the way back for a project human whose credential expired, was revoked or leaked. It needs the data folder
    /// itself and a stopped server; no network endpoint does this.
    /// </summary>
    private static Command ResetHuman(CommandFactory factory)
    {
        var dataDir = new Option<string?>("--data-dir") { Description = "The stopped server's data folder (default AGENT_TEAM_HOME or ~/.agent-team)" };
        var command = factory.Create("reset-human",
            "With the server stopped: replace the project human's credential and board links (--server names its origin)", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("admin reset-human", "only the owner recovers the human credential");
            if (ctx.Agent != Identity.Human)
                throw new CliException(ErrorCodes.HumanOnly, "Only the human recovers the human credential.");
            if (ctx.ExplicitServer is not { } server)
                throw new CliException(ErrorCodes.ValidationError, "Name the server the new credential is for with --server <origin>.",
                    new() { ["field"] = "server" });
            var origin = CredentialStore.Origin(server);
            var wanted = ctx.ProjectOption?.Trim() ?? ctx.Located?.Config.ProjectId
                ?? throw new CliException(ErrorCodes.ProjectNotFound, "Run this in the project folder or use --project <id|name>.");
            var dir = Path.GetFullPath(ctx.Parse.GetValue(dataDir) ?? ctx.Env.DataDirectory, ctx.Env.CurrentDirectory);
            if (!File.Exists(Path.Combine(dir, SqliteTeamStore.DatabaseFileName)))
                throw new CliException(ErrorCodes.ValidationError, $"No Agent Team database in {dir}. Name the server's data folder with --data-dir.",
                    new() { ["field"] = "data-dir" });
            using var alone = Alone(dir);
            using var store = new SqliteTeamStore(dir);
            var core = new AgentTeam.Core.TeamCore(store, ctx.Env.Time);
            (string Project, DateTimeOffset ExpiresAt) reset;
            try
            {
                reset = await core.Admission.ResetHumanAsync(wanted,
                    (project, secret) => ctx.Credentials.SaveResetHuman(project, secret, origin), ct);
            }
            catch (AgentTeam.Core.Domain.TeamException ex)
            {
                throw new CliException(ex.Code, ex.Message);
            }
            ctx.Printer.Result(new { project = reset.Project, server = origin, reset.ExpiresAt }, () =>
            {
                ctx.Printer.Line($"New human credential for project {reset.Project}, valid until {reset.ExpiresAt:u}, saved to {ctx.Credentials.FilePath}.");
                ctx.Printer.Line("Previous human credentials, board links and unused invitations no longer work.");
                ctx.Printer.Line("Restart the server and check `team sessions` for agents you did not invite.");
            });
            return 0;
        });
        command.Add(dataDir);
        return command;
    }

    private static IDisposable Alone(string dir)
    {
        try
        {
            return InstanceLock.Recover(dir);
        }
        catch (UnauthorizedAccessException)
        {
            throw new CliException(ErrorCodes.ValidationError, $"Cannot write to {dir}: run this as the owner of the data folder.");
        }
        catch (IOException)
        {
            throw new CliException(ErrorCodes.ValidationError, $"Stop the server first: {dir} is in use.");
        }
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
            // One already bound here (a reset) replaced the old one.
            var human = ctx.Credentials.Get(project, Identity.Human, origin) ?? legacy.GetValueOrDefault(Identity.Human)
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
