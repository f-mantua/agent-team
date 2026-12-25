using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using AgentTeam.Cli;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>T-36 #20: a project created on loopback HTTP keeps working when Compose moves to TLS on the same port.</summary>
public sealed class UpgradeTests
{
    [Fact]
    public async Task An_http_project_with_an_old_credentials_file_moves_to_the_compose_https_origin()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var root = Directory.CreateTempSubdirectory("upgrade-test-").FullName;
        var http = $"http://127.0.0.1:{port}";
        var https = $"https://127.0.0.1:{port}";
        var env = new CliEnvironment
        {
            CurrentDirectory = root,
            UserHome = root,
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = Path.Combine(root, "private") },
            Out = new StringWriter(),
            Error = new StringWriter(),
        };
        async Task ServingAsync(string origin, string[] args, Func<Task> work)
        {
            using var stop = new CancellationTokenSource();
            var serving = CliApp.RunAsync(["serve", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), .. args], env, stop.Token);
            try
            {
                for (var i = 0; i < 100 && !serving.IsCompleted; i++)
                {
                    if (await CliApp.RunAsync(["health", "--server", origin], env with { Error = new StringWriter() }) == 0) break;
                    await Task.Delay(50);
                }
                Assert.False(serving.IsCompleted, env.Error.ToString());
                await work();
            }
            finally
            {
                stop.Cancel();
                await serving;
            }
        }
        async Task<int> TeamAsync(params string[] args) => await CliApp.RunAsync(args, env);

        try
        {
            await ServingAsync(http, [], async () => Assert.Equal(0, await TeamAsync("--server", http, "init", "--name", "old")));
            var id = ProjectConfig.Find(root)!.Value.Config.ProjectId;
            var store = new CredentialStore(env.DataDirectory);
            var token = store.Get(id, "human", http)!;
            File.WriteAllText(store.FilePath, JsonSerializer.Serialize(
                new Dictionary<string, Dictionary<string, string>> { [id] = new() { ["human"] = token } }));

            await ServingAsync(https, ["--network", "--local-compose", "--origin", https], async () =>
            {
                Assert.NotEqual(0, await TeamAsync("--server", https, "members"));
                Assert.True(await TeamAsync("admin", "bind-credentials", "--server", https) == 0, env.Error.ToString());
                Assert.Equal(0, await TeamAsync("members"));
                Assert.Equal(0, await TeamAsync("renew"));
                Assert.Equal(0, await TeamAsync("invite", "dev-1", "--role", "dev"));
            });
            Assert.DoesNotContain(token, env.Out.ToString() + env.Error, StringComparison.Ordinal);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(root, true);
        }
    }
}
