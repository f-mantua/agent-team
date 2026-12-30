using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli.Client;
using AgentTeam.Storage.Sqlite;

namespace AgentTeam.Cli.Tests;

public sealed class CertificateRenewalTests : IDisposable
{
    const int Port = 5299;
    const string Origin = "https://127.0.0.1:5299";
    readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    string Volume => Path.Combine(dirs.Root, "volume");
    string Cert => Path.Combine(Volume, "server.crt");
    string Key => Path.Combine(Volume, "server.key");

    void Issue(double days, string name = "CN=127.0.0.1")
    {
        Directory.CreateDirectory(Volume);
        var pair = GeneratePair(days, name);
        File.WriteAllText(Cert, pair.Certificate);
        File.WriteAllText(Key, pair.Key);
    }

    static (string Certificate, string Key) GeneratePair(double days, string name)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-365), DateTimeOffset.UtcNow.AddDays(days));
        return (cert.ExportCertificatePem(), rsa.ExportPkcs8PrivateKeyPem());
    }

    CliEnvironment Owner => Cli.Offline(dirs) with
    {
        ComposeExec = (_, args, _, _) => Task.FromResult<string?>(args[^1] switch
        {
            "/data/server.crt" => File.ReadAllText(Cert),
            "/data/admin.token" => "fixture",
            _ => null,
        }),
    };

    Task<CliResult> RenewAsync(params string[] args) =>
        Cli.RunAsync(Owner, ["admin", "renew-compose", "--data-dir", Volume, .. args]);

    async Task ImportAsync(int port)
    {
        var res = await Cli.RunAsync(Owner, ["admin", "import-compose", "--server", $"https://127.0.0.1:{port}"]);
        Assert.True(res.ExitCode == 0, res.Error);
    }

    /// <summary>A TLS server that says it is healthy, with the certificate that is in the volume at each connection.</summary>
    async Task ServeAsync(TcpListener listener, CancellationToken ct)
    {
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(ct);
            try
            {
                using var pair = X509Certificate2.CreateFromPemFile(Cert, Key);
                await using var tls = new SslStream(client.GetStream());
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = pair }, ct);
                if (await tls.ReadAsync(new byte[4096], ct) == 0) continue;
                const string Json = """{"status":"ok","version":"0.0.0","protocol":2}""";
                await tls.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Json.Length}\r\nConnection: close\r\n\r\n{Json}"), ct);
            }
            catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
            {
                // The client refused the certificate.
            }
        }
    }

    async Task WithServerAsync(Func<Uri, CancellationToken, Task> check)
    {
        Issue(10);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = ServeAsync(listener, stop.Token);
        try
        {
            await check(new Uri($"https://127.0.0.1:{port}"), stop.Token);
        }
        finally
        {
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serving);
        }
    }

    [Fact]
    public Task A_client_that_is_open_during_the_renewal_works_again_after_the_import() =>
        WithServerAsync(async (server, ct) =>
        {
            await ImportAsync(server.Port);
            using var open = TeamApiClient.Create(Owner, server.AbsoluteUri, "token");
            await open.HealthAsync(ct);
            Assert.Equal(0, (await RenewAsync()).ExitCode);
            await Assert.ThrowsAsync<CliException>(() => open.HealthAsync(ct));
            await ImportAsync(server.Port);
            using var fresh = TeamApiClient.Create(Owner, server.AbsoluteUri, "token");
            await fresh.HealthAsync(ct);
            await open.HealthAsync(ct);
        });

    string LocalCertificate => Path.Combine(dirs.DataDir, "server.crt");
    string LocalBinding => Path.Combine(dirs.DataDir, "admin.origin");

    void SaveLocalCertificate(string? origin)
    {
        Directory.CreateDirectory(dirs.DataDir);
        File.Copy(Cert, LocalCertificate);
        if (origin != null) File.WriteAllText(LocalBinding, origin + "\n");
    }

    [Theory]
    [InlineData(Origin, Origin, true)]
    [InlineData(Origin, "https://127.0.0.1:5300", false)]
    [InlineData("http://127.0.0.1:5299", "http://127.0.0.1:5299", false)]
    [InlineData(null, Origin, false)]
    public async Task Doctor_warns_only_for_the_bound_local_https_origin(string? binding, string server, bool warns)
    {
        Issue(10);
        SaveLocalCertificate(binding);
        var result = await Cli.RunAsync(Owner, ["doctor", "--server", server]);
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal(warns, result.Out.Contains("TLS certificate expires", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("missing certificate")]
    [InlineData("damaged certificate")]
    [InlineData("different origin")]
    [InlineData("missing binding")]
    [InlineData("different certificate")]
    public Task Open_client_rechecks_the_local_pin_and_binding_on_each_connection(string change) =>
        WithServerAsync(async (server, ct) =>
        {
            SaveLocalCertificate(server.GetLeftPart(UriPartial.Authority));
            using var client = TeamApiClient.Create(Owner, server.AbsoluteUri, "token");
            await client.HealthAsync(ct);
            switch (change)
            {
                case "unchanged": await client.HealthAsync(ct); return;
                case "missing certificate": File.Delete(LocalCertificate); break;
                case "damaged certificate": File.WriteAllText(LocalCertificate, "invalid"); break;
                case "different origin": File.WriteAllText(LocalBinding, "https://127.0.0.1:1"); break;
                case "missing binding": File.Delete(LocalBinding); break;
                case "different certificate":
                    File.WriteAllText(LocalCertificate, GeneratePair(20, "CN=127.0.0.1").Certificate);
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
            await Assert.ThrowsAsync<CliException>(() => client.HealthAsync(ct));
        });

    [Theory]
    [InlineData("the key of another certificate")]
    [InlineData("a certificate of a company")]
    [InlineData("a damaged certificate")]
    [InlineData("a damaged key")]
    [InlineData("no key")]
    [InlineData("the certificate is a link")]
    public async Task Renewal_rejects_invalid_or_foreign_pairs_without_replacing_the_certificate(string kind)
    {
        Issue(5, kind.Contains("company", StringComparison.Ordinal) ? "CN=Company" : "CN=127.0.0.1");
        switch (kind)
        {
            case "the key of another certificate":
                using (var other = RSA.Create(2048)) File.WriteAllText(Key, other.ExportPkcs8PrivateKeyPem());
                break;
            case "a damaged certificate": File.WriteAllText(Cert, "nonsense"); break;
            case "a damaged key": File.WriteAllText(Key, "nonsense"); break;
            case "no key": File.Delete(Key); break;
            case "the certificate is a link":
                Assert.SkipWhen(OperatingSystem.IsWindows(), "links need rights on Windows");
                File.Move(Cert, Path.Combine(dirs.Root, "real.crt"));
                File.CreateSymbolicLink(Cert, Path.Combine(dirs.Root, "real.crt"));
                break;
        }
        var before = File.ReadAllText(Cert);
        var res = await RenewAsync();
        Assert.NotEqual(0, res.ExitCode);
        Assert.StartsWith("error[", res.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Cert));
        Assert.DoesNotContain(Directory.GetFiles(Volume), f => Path.GetFileName(f).StartsWith("server.crt.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Renewing_twice_keeps_the_key_and_the_files_private()
    {
        Issue(-35);
        var key = File.ReadAllText(Key);
        Assert.Equal(0, (await RenewAsync()).ExitCode);
        var first = File.ReadAllText(Cert);
        Assert.Equal(0, (await RenewAsync()).ExitCode);
        Assert.NotEqual(first, File.ReadAllText(Cert));
        Assert.Equal(key, File.ReadAllText(Key));
        using var pair = X509Certificate2.CreateFromPemFile(Cert, Key);
        Assert.True(pair.HasPrivateKey);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Cert));
    }

    [Theory]
    [InlineData(30.5, false, "")]
    [InlineData(29.5, true, "expires")]
    [InlineData(-1, true, "expired")]
    public async Task Doctor_warns_in_the_last_30_days_and_still_exits_0(double days, bool warns, string word)
    {
        Issue(days);
        await ImportAsync(Port);
        var text = await Cli.RunAsync(Owner, ["doctor", "--server", Origin]);
        var json = await Cli.RunAsync(Owner, ["doctor", "--server", Origin, "--json"]);
        var other = await Cli.RunAsync(Owner, ["doctor", "--server", "http://127.0.0.1:5199"]);
        Assert.Equal(other.ExitCode, text.ExitCode); // the warning alone changes nothing
        Assert.Equal(warns, text.Out.Contains("TLS certificate " + word, StringComparison.Ordinal) && text.Out.Contains("renew-compose", StringComparison.Ordinal));
        using var parsed = System.Text.Json.JsonDocument.Parse(json.Out);
        Assert.Equal(warns, parsed.RootElement.TryGetProperty("certificateWarning", out var w) && w.ValueKind == System.Text.Json.JsonValueKind.String);
        Assert.DoesNotContain("TLS certificate", other.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_damaged_import_is_a_warning_and_not_a_crash()
    {
        Issue(100);
        await ImportAsync(Port);
        File.WriteAllText(Path.Combine(Owner.DataDirectory, "compose-5299.json"), "{ nonsense");
        var res = await Cli.RunAsync(Owner, ["doctor", "--server", Origin]);
        Assert.Contains("Cannot read the saved TLS certificate", res.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Expired_pair_is_renewed_offline_and_reimport_updates_the_pin()
    {
        Issue(-1);
        var key = File.ReadAllText(Key);
        var result = await RenewAsync();
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Contains("import-compose", result.Out);
        Assert.Equal(key, File.ReadAllText(Key));
        using var renewed = X509Certificate2.CreateFromPemFile(Cert, Key);
        Assert.True(renewed.MatchesHostname("127.0.0.1", allowCommonName: false));
        Assert.True(renewed.NotAfter.ToUniversalTime() > DateTime.UtcNow.AddDays(360));
        await ImportAsync(Port);
        var pin = File.ReadAllText(Path.Combine(Owner.DataDirectory, "compose-5299.json"));
        using var saved = System.Text.Json.JsonDocument.Parse(pin);
        Assert.Equal(renewed.ExportCertificatePem(), saved.RootElement.GetProperty("Certificate").GetString());
    }

    [Fact]
    public async Task Renewal_refuses_a_running_server()
    {
        Issue(10);
        var original = File.ReadAllText(Cert);
        using (InstanceLock.Serve(Volume))
            Assert.Contains("Stop the server", (await RenewAsync()).Error);
        Assert.Equal(original, File.ReadAllText(Cert));
    }

    [Fact]
    public async Task Renewal_refuses_non_owner_identities()
    {
        Issue(10);
        var original = File.ReadAllText(Cert);
        Assert.NotEqual(0, (await RenewAsync("--as", "dev")).ExitCode);
        Assert.Equal(original, File.ReadAllText(Cert));
    }

    [Fact]
    public async Task Doctor_warns_about_imported_pin_and_clears_after_reimport()
    {
        Issue(28);
        string[] doctor = ["doctor", "--server", Origin, "--json"];
        await ImportAsync(Port);
        Assert.Contains("renew-compose", (await Cli.RunAsync(Owner, doctor)).Out);
        Assert.Equal(0, (await RenewAsync()).ExitCode);
        await ImportAsync(Port);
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
}
