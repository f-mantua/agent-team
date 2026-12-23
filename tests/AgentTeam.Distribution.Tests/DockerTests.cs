using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using AgentTeam.Contracts;

namespace AgentTeam.Distribution.Tests;

/// <summary>
/// The server image (specs/003 US2): built from the repository Dockerfile, run with the port published on 127.0.0.1
/// and a fresh volume. Gated by AGENT_TEAM_DOCKER_TESTS.
/// </summary>
public sealed class DockerTests(DockerTests.Image image) : IClassFixture<DockerTests.Image>
{
    [Fact]
    public async Task The_container_becomes_healthy_quickly_and_answers_on_loopback()
    {
        await using var c = await image.RunAsync();

        var healthy = await c.WaitHealthyAsync(TimeSpan.FromSeconds(10));
        using var http = await c.ClientAsync();
        var health = await http.GetFromJsonAsync<HealthDto>($"{c.Url}/api/v2/health", TeamJson.Options);

        Assert.True(healthy, await c.LogsAsync());
        Assert.Equal(Image.Version, health!.Version);
    }

    [Fact]
    public async Task The_server_runs_as_a_non_root_user_and_team_works_inside()
    {
        await using var c = await image.RunAsync();
        await c.WaitHealthyAsync(TimeSpan.FromSeconds(10));

        var uid = await Docker("exec", c.Name, "id", "-u");
        var health = await Docker("exec", c.Name, "env", "AGENT_TEAM_HOME=/data/probe", "team", "health", "--server", "https://127.0.0.1:5199");
        var version = await Docker("exec", c.Name, "team", "--version");

        Assert.NotEqual("0", uid.Out.Trim());
        Assert.True(health.ExitCode == 0, health.Error);
        Assert.Contains($"server {Image.Version}", health.Out);
        Assert.Equal(Image.Version, version.Out.Trim());
    }

    [Fact]
    public async Task Data_survives_recreating_the_container_with_the_same_volume()
    {
        var volume = "agent-team-test-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            string projectId;
            await using (var first = await image.RunAsync(volume))
            {
                await first.WaitHealthyAsync(TimeSpan.FromSeconds(10));
                using var http = await first.ClientAsync();
                var created = await http.PostAsJsonAsync($"{first.Url}/api/v2/projects", new { name = "persisted" }, TeamJson.Options);
                Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
                projectId = (await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TeamJson.Options))
                    .GetProperty("project").GetProperty("id").GetString()!;
            }
            await using var second = await image.RunAsync(volume);
            await second.WaitHealthyAsync(TimeSpan.FromSeconds(10));
            using var http2 = await second.ClientAsync();

            var projects = await http2.GetStringAsync($"{second.Url}/api/v2/projects");

            Assert.Contains(projectId, projects);
            Assert.Contains("persisted", projects);
        }
        finally
        {
            await Docker("volume", "rm", "-f", volume);
        }
    }

    [Fact]
    public async Task The_container_stops_cleanly_within_the_shutdown_timeout()
    {
        await using var c = await image.RunAsync();
        await c.WaitHealthyAsync(TimeSpan.FromSeconds(10));

        var stop = await Docker("stop", "--time", "10", c.Name);
        var exit = await Docker("inspect", "--format", "{{.State.ExitCode}}", c.Name);

        // Stopped by SIGTERM, not killed at the 10 s deadline: exit code 0 (a kill is 137), and under 9 s (T-20, was 6 s).
        Assert.True(stop.Elapsed < TimeSpan.FromSeconds(9), $"docker stop took {stop.Elapsed} (kill after 10 s)");
        Assert.Equal("0", exit.Out.Trim());
    }

    [Fact]
    public async Task The_published_port_is_bound_to_loopback_only_by_the_compose_file()
    {
        image.Require();
        var compose = await File.ReadAllTextAsync(Path.Combine(Repo.Root, "compose.yaml"));

        Assert.Contains("\"127.0.0.1:${AGENT_TEAM_PORT:-5199}:5199\"", compose);
        Assert.Contains("restart: unless-stopped", compose);
        Assert.Contains("agent-team-data:/data", compose);
    }

    internal static Task<Repo.Result> Docker(params string[] args) =>
        Repo.RunAsync("docker", args, timeout: TimeSpan.FromMinutes(10));

    public sealed class Image : IAsyncLifetime
    {
        public const string Version = "0.0.0-dockertest.1";
        public static readonly string Tag = "agent-team:dockertest-" + Guid.NewGuid().ToString("N");
        private string? skip;

        public void Require() => Gate.Check(Gate.DockerVariable, () => skip);

        public async ValueTask InitializeAsync()
        {
            if (Environment.GetEnvironmentVariable(Gate.DockerVariable) == "skip")
            {
                return;
            }
            if (!Repo.OnPath("docker"))
            {
                skip = "docker is not installed (on WSL: Docker Desktop → Settings → Resources → WSL integration)";
                return;
            }
            var info = await Docker("info", "--format", "{{.ServerVersion}}");
            if (info.ExitCode != 0)
            {
                skip = "docker is not usable: " + info.Error.Trim();
                return;
            }
            var build = await Docker("build", "-t", Tag, "--build-arg", "VERSION=" + Version, Repo.Root);
            if (build.ExitCode != 0)
            {
                // A broken Dockerfile is a failure, not a reason to skip.
                throw new InvalidOperationException("docker build failed: " + build.Error + build.Out);
            }
        }

        public async Task<Container> RunAsync(string? volume = null)
        {
            Require();
            var port = FreePort();
            var name = "agent-team-test-" + Guid.NewGuid().ToString("N")[..8];
            var run = await Docker("run", "-d", "--name", name, "-p", $"127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}:5199",
                "--health-cmd", "AGENT_TEAM_HOME=/data/probe team health --server https://127.0.0.1:5199",
                "-v", (volume ?? name) + ":/data", Tag, "serve", "--network", "--local-compose",
                "--host", "0.0.0.0", "--origin", $"https://127.0.0.1:{port}", "--data-dir", "/data");
            Assert.True(run.ExitCode == 0, run.Error);
            return new Container(name, port, ownsVolume: volume is null);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static int FreePort()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
    }

    public sealed class Container(string name, int port, bool ownsVolume) : IAsyncDisposable
    {
        public string Name { get; } = name;
        public string Url { get; } = $"https://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";

        public async Task<HttpClient> ClientAsync()
        {
            var pem = await Docker("exec", Name, "cat", "/data/server.crt");
            using var pin = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem.Out);
            var expected = pin.RawData;
            var client = new HttpClient(new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (_, peer, _, _) =>
                    peer != null && peer.RawData.AsSpan().SequenceEqual(expected)
            });
            var admin = await Docker("exec", Name, "cat", "/data/admin.token");
            client.DefaultRequestHeaders.Authorization = new("Bearer", admin.Out.Trim());
            return client;
        }

        public async Task<bool> WaitHealthyAsync(TimeSpan within)
        {
            var deadline = DateTime.UtcNow + within;
            while (DateTime.UtcNow < deadline)
            {
                var state = await Docker("inspect", "--format", "{{.State.Health.Status}}", Name);
                if (state.Out.Trim() == "healthy")
                {
                    return true;
                }
                await Task.Delay(250);
            }
            return false;
        }

        public async Task<string> LogsAsync() => (await Docker("logs", Name)).Out;

        public async ValueTask DisposeAsync()
        {
            await Docker("rm", "-f", Name);
            if (ownsVolume)
            {
                await Docker("volume", "rm", "-f", Name);
            }
        }
    }
}
