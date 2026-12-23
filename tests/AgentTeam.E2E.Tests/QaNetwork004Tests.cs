using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>QA acceptance probe for specs/004 US1 (T-36): network mode with the operator's own certificate, on loopback.</summary>
public sealed class QaNetwork004Tests
{
    [Fact]
    public async Task Operator_certificate_serves_only_the_advertised_name_and_unsafe_starts_fail()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var root = Directory.CreateTempSubdirectory("qa-network-").FullName;
        var certPath = Path.Combine(root, "phone.crt");
        var keyPath = Path.Combine(root, "phone.key");
        using (var rsa = RSA.Create(2048))
        {
            var request = new CertificateRequest("CN=phone.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("phone.test");
            request.CertificateExtensions.Add(san.Build());
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllText(certPath, made.ExportCertificatePem());
            File.WriteAllText(keyPath, rsa.ExportPkcs8PrivateKeyPem());
        }
        var env = new CliEnvironment
        {
            CurrentDirectory = root,
            UserHome = root,
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = Path.Combine(root, "private") },
            Out = new StringWriter(),
            Error = new StringWriter(),
        };
        var origin = $"https://phone.test:{port}";
        string[] Serve(params string[] more) => ["serve", "--host", "127.0.0.1", "--port", port.ToString(), .. more];
        async Task RefusedAsync(params string[] args)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.NotEqual(0, await CliApp.RunAsync(args, env, limit.Token));
            Assert.False(limit.IsCancellationRequested, "The server started: " + string.Join(' ', args));
        }

        await RefusedAsync("serve", "--host", "0.0.0.0", "--port", port.ToString());
        await RefusedAsync(Serve("--network", "--origin", origin));
        await RefusedAsync(Serve("--network", "--origin", $"https://other.test:{port}", "--cert", certPath, "--key", keyPath));
        await RefusedAsync(Serve("--network", "--origin", $"http://phone.test:{port}", "--cert", certPath, "--key", keyPath));

        using var stop = new CancellationTokenSource();
        var serving = CliApp.RunAsync(Serve("--network", "--origin", origin, "--cert", certPath, "--key", keyPath), env, stop.Token);
        try
        {
            using var expected = X509Certificate2.CreateFromPem(File.ReadAllText(certPath));
            using var http = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, peer, _, _) => expected.Equals(peer),
            });
            async Task<HttpStatusCode> HealthAsync(string host)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://127.0.0.1:{port}{Routes.Health}");
                request.Headers.Host = host;
                using var response = await http.SendAsync(request);
                return response.StatusCode;
            }
            var status = HttpStatusCode.ServiceUnavailable;
            for (var i = 0; i < 100 && !serving.IsCompleted && status != HttpStatusCode.OK; i++)
            {
                try { status = await HealthAsync($"phone.test:{port}"); }
                catch (HttpRequestException) { await Task.Delay(50); }
            }
            Assert.False(serving.IsCompleted, env.Error.ToString());
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal(HttpStatusCode.Forbidden, await HealthAsync($"127.0.0.1:{port}"));
            Assert.Equal(HttpStatusCode.Forbidden, await HealthAsync($"other.test:{port}"));
        }
        finally
        {
            stop.Cancel();
            await serving;
            Directory.Delete(root, true);
        }
    }
}
