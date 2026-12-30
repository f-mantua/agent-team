using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli.Client;

namespace AgentTeam.Cli.Tests;

/// <summary>QA probes for the renewal of the Docker server's certificate (T-77).</summary>
public sealed class QaRenewal77Tests : IDisposable
{
    readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    string Volume => Path.Combine(dirs.Root, "volume");
    string Cert => Path.Combine(Volume, "server.crt");
    string Key => Path.Combine(Volume, "server.key");

    void Issue(double days, string name = "CN=127.0.0.1")
    {
        Directory.CreateDirectory(Volume);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-365), DateTimeOffset.UtcNow.AddDays(days));
        File.WriteAllText(Cert, cert.ExportCertificatePem());
        File.WriteAllText(Key, rsa.ExportPkcs8PrivateKeyPem());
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

    Task<CliResult> Renew() => Cli.RunAsync(Owner, ["admin", "renew-compose", "--data-dir", Volume]);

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

    [Fact]
    public async Task A_client_that_is_open_during_the_renewal_works_again_after_the_import()
    {
        Issue(10);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var serving = ServeAsync(listener, stop.Token);
        await ImportAsync(port);
        var origin = $"https://127.0.0.1:{port}";
        using var open = TeamApiClient.Create(Owner, origin, "token"); // as a runner of `team up` has it for days
        async Task<string> TryAsync(TeamApiClient client)
        {
            try
            {
                await client.HealthAsync(stop.Token);
                return "ok";
            }
            catch (CliException ex)
            {
                return ex.Code;
            }
        }

        var before = await TryAsync(open);
        Assert.Equal(0, (await Renew()).ExitCode);
        var renewed = await TryAsync(open);
        await ImportAsync(port);
        using var fresh = TeamApiClient.Create(Owner, origin, "token");
        var freshAfter = await TryAsync(fresh);
        var openAfter = await TryAsync(open);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serving);
        TestContext.Current.TestOutputHelper!.WriteLine($"QA before={before} renewed={renewed} new client after import={freshAfter} open client after import={openAfter}");

        Assert.Equal("ok", before);
        Assert.NotEqual("ok", renewed); // the pin still protects
        Assert.Equal("ok", freshAfter);
        Assert.Equal("ok", openAfter);
    }

    [Theory]
    [InlineData("the key of another certificate")]
    [InlineData("a certificate of a company")]
    [InlineData("a damaged certificate")]
    [InlineData("a damaged key")]
    [InlineData("no key")]
    [InlineData("the certificate is a link")]
    public async Task What_is_not_our_pair_stays_as_it_is(string kind)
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
        var res = await Renew();
        TestContext.Current.TestOutputHelper!.WriteLine($"QA {kind}: {res.Error.Trim()}");
        Assert.NotEqual(0, res.ExitCode);
        Assert.StartsWith("error[", res.Error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Cert));
        Assert.DoesNotContain(Directory.GetFiles(Volume), f => Path.GetFileName(f).StartsWith("server.crt.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Renewing_twice_keeps_the_key_and_the_files_private()
    {
        Issue(-400 + 365);
        var key = File.ReadAllText(Key);
        Assert.Equal(0, (await Renew()).ExitCode);
        var first = File.ReadAllText(Cert);
        Assert.Equal(0, (await Renew()).ExitCode);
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
    public async Task Doctor_warns_from_30_days_and_still_exits_0(double days, bool warns, string word)
    {
        Issue(days);
        await ImportAsync(5299);
        var text = await Cli.RunAsync(Owner, ["doctor", "--server", "https://127.0.0.1:5299"]);
        var json = await Cli.RunAsync(Owner, ["doctor", "--server", "https://127.0.0.1:5299", "--json"]);
        var other = await Cli.RunAsync(Owner, ["doctor", "--server", "http://127.0.0.1:5199"]);
        TestContext.Current.TestOutputHelper!.WriteLine($"QA {days}: exit {text.ExitCode} {text.Out.Split('\n')[0]}");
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
        await ImportAsync(5299);
        File.WriteAllText(Path.Combine(Owner.DataDirectory, "compose-5299.json"), "{ nonsense");
        var res = await Cli.RunAsync(Owner, ["doctor", "--server", "https://127.0.0.1:5299"]);
        Assert.Contains("Cannot read the saved TLS certificate", res.Out, StringComparison.Ordinal);
    }
}
