using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Storage.Sqlite;

namespace AgentTeam.Cli.Tests;

public sealed class CertificateRenewalTests : IDisposable
{
    private const string Origin = "https://127.0.0.1:5299";
    private readonly TempDirs dirs = new();
    private string Volume => Path.Combine(dirs.Root, "volume");
    private string Cert => Path.Combine(Volume, "server.crt");
    private string Key => Path.Combine(Volume, "server.key");
    private string[] Renew => ["admin", "renew-compose", "--data-dir", Volume];

    private void Issue(int days)
    {
        Directory.CreateDirectory(Volume);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-365), DateTimeOffset.UtcNow.AddDays(days));
        File.WriteAllText(Cert, cert.ExportCertificatePem());
        File.WriteAllText(Key, rsa.ExportPkcs8PrivateKeyPem());
    }

    private CliEnvironment Owner => Cli.Offline(dirs) with
    {
        ComposeExec = (_, args, _, _) => Task.FromResult<string?>(args.Last() switch
        {
            "/data/server.crt" => File.ReadAllText(Cert),
            "/data/admin.token" => "fixture",
            _ => null
        })
    };

    [Fact]
    public async Task Expired_pair_is_renewed_offline_and_reimport_updates_the_pin()
    {
        Issue(-1);
        var key = File.ReadAllText(Key);
        var result = await Cli.RunAsync(Owner, Renew);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Contains("import-compose", result.Out);
        Assert.Equal(key, File.ReadAllText(Key));
        using var renewed = X509Certificate2.CreateFromPemFile(Cert, Key);
        Assert.True(renewed.MatchesHostname("127.0.0.1", allowCommonName: false));
        Assert.True(renewed.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(360));
        Assert.Equal(0, (await Cli.RunAsync(Owner, ["admin", "import-compose", "--server", Origin])).ExitCode);
        var pin = File.ReadAllText(Path.Combine(Owner.DataDirectory, "compose-5299.json"));
        using var saved = System.Text.Json.JsonDocument.Parse(pin);
        Assert.Equal(renewed.ExportCertificatePem(), saved.RootElement.GetProperty("Certificate").GetString());
    }

    [Fact]
    public async Task No_replacement_during_service_or_by_agents()
    {
        Issue(10);
        var original = File.ReadAllText(Cert);
        using (InstanceLock.Serve(Volume))
            Assert.Contains("Stop the server", (await Cli.RunAsync(Owner, Renew)).Error);
        Assert.NotEqual(0, (await Cli.RunAsync(Owner, [.. Renew, "--as", "dev"])).ExitCode);
        Assert.Equal(original, File.ReadAllText(Cert));
    }

    [Fact]
    public async Task Doctor_warns_about_imported_pin_and_clears_after_reimport()
    {
        Issue(28);
        string[] import = ["admin", "import-compose", "--server", Origin];
        string[] doctor = ["doctor", "--server", Origin, "--json"];
        Assert.Equal(0, (await Cli.RunAsync(Owner, import)).ExitCode);
        Assert.Contains("renew-compose", (await Cli.RunAsync(Owner, doctor)).Out);
        Assert.Equal(0, (await Cli.RunAsync(Owner, Renew)).ExitCode);
        Assert.Equal(0, (await Cli.RunAsync(Owner, import)).ExitCode);
        Assert.DoesNotContain("renew-compose", (await Cli.RunAsync(Owner, doctor)).Out);
    }

    [Fact]
    public async Task Expired_compose_startup_explains_recovery()
    {
        Issue(-1);
        var result = await Cli.RunAsync(Owner, ["serve", "--network", "--local-compose", "--origin", Origin, "--data-dir", Volume]);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("renew-compose", result.Error);
    }

    public void Dispose() => dirs.Dispose();
}
