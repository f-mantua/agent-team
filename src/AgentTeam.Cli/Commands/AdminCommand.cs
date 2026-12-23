using System.CommandLine;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    private static void WritePrivate(string path, string value)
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
            if (ctx.Agent != Identity.Human || ctx.ServerOption == null ||
                new Uri(CredentialStore.Origin(ctx.ServerOption)) is not { Scheme: "https", Host: "127.0.0.1" } origin)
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
            WritePrivate(Path.Combine(dir,"server.crt"),pem);
            WritePrivate(Path.Combine(dir,"admin.token"),secret);
            WritePrivate(Path.Combine(dir,"admin.origin"),origin.GetLeftPart(UriPartial.Authority));
            ctx.Printer.Line("Imported local owner access. Trust the public server.crt in your browser before opening the board.");
            return 0;
        }));
        return admin;
    }
}
