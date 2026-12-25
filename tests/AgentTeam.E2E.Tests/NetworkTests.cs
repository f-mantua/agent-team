using AgentTeam.Cli;
using AgentTeam.Server;
using AgentTeam.Contracts;
using System.Net;
using System.Net.Sockets;

namespace AgentTeam.E2E.Tests;

public sealed class NetworkTests
{
    [Fact]
    public void Network_without_certificate_fails_before_binding() =>
        Assert.Throws<ArgumentException>(() => ServerHost.Build(new ServerOptions
        { Network = true, Origin = new Uri("https://127.0.0.1:5199") }));

    [Fact]
    public void Wildcard_without_network_mode_fails_before_binding() =>
        Assert.Throws<ArgumentException>(() => ServerHost.Build(new ServerOptions { Host = "0.0.0.0" }));

    [Fact]
    public async Task Isolated_compose_profile_uses_pinned_TLS_and_private_bootstrap()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var root = Directory.CreateTempSubdirectory("tls-test-").FullName;
        var origin = $"https://127.0.0.1:{port}";
        var env = new CliEnvironment
        {
            CurrentDirectory = root, UserHome = root, Variables = new Dictionary<string,string?>
            {
                [CliEnvironment.HomeVariable] = Path.Combine(root,"private"),
                [CliEnvironment.ServerVariable] = origin,
            },
            Out = new StringWriter(), Error = new StringWriter()
        };
        using var stop = new CancellationTokenSource();
        var serving = CliApp.RunAsync(["serve","--port",port.ToString(),"--network","--local-compose","--origin",origin],env,stop.Token);
        try
        {
            for (var i = 0; i < 100 && !serving.IsCompleted; i++)
            {
                if (File.Exists(Path.Combine(env.DataDirectory,"admin.token")) &&
                    await CliApp.RunAsync(["health"],env) == 0) break;
                await Task.Delay(50);
            }
            Assert.False(serving.IsCompleted,env.Error.ToString());
            Assert.Equal(0, await CliApp.RunAsync(["init","--name","tls"],env));
            var output = new StringWriter();
            Assert.Equal(0, await CliApp.RunAsync(["board","--web","--no-open","--qr"],env with { Out = output }));
            Assert.Contains(origin + "/board/",output.ToString());
            Assert.Contains("█",output.ToString());
            using var pin = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(
                File.ReadAllText(Path.Combine(env.DataDirectory, "server.crt")));
            using var trusted = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, peer, _, _) => pin.Equals(peer)
            });
            using var badHost = new HttpRequestMessage(HttpMethod.Get, origin + Routes.Health);
            badHost.Headers.Host = "other.invalid";
            Assert.Equal(HttpStatusCode.Forbidden, (await trusted.SendAsync(badHost)).StatusCode);
            trusted.DefaultRequestHeaders.Add("Origin", "https://other.invalid");
            Assert.Equal(HttpStatusCode.Forbidden, (await trusted.GetAsync(origin + Routes.Health)).StatusCode);
            using var untrusted = new HttpClient();
            await Assert.ThrowsAsync<HttpRequestException>(() => untrusted.GetAsync(origin + Routes.Health));
        }
        finally
        {
            stop.Cancel();
            await serving;
        }
    }
}
