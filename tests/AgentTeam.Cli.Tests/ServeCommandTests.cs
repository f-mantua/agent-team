using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class ServeCommandTests
{
    [Fact]
    public async Task Serve_listens_on_loopback_and_stops_on_cancel()
    {
        using var dirs = new TempDirs();
        var port = WaitCommandTests.ClosedPort();
        var dataDir = Path.Combine(dirs.Root, "data");
        using var cts = new CancellationTokenSource();

        var serve = Cli.RunAsync(Cli.Offline(dirs), ["serve", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--data-dir", dataDir], cts.Token);
        var server = $"http://127.0.0.1:{port}";
        var health = await PollHealthAsync(server, serve);
        var init = await Cli.RunAsync(Cli.Offline(dirs), ["--server", server, "init", "--name", "shop"]);
        var status = await Cli.RunAsync(Cli.Offline(dirs), ["status"]);
        cts.Cancel();
        var res = await serve.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("ok", health.Status);
        Assert.Equal(0, init.ExitCode);
        Assert.Equal(0, status.ExitCode);
        Assert.Contains("shop", status.Out);
        Assert.Equal(0, res.ExitCode);
        Assert.Contains(server, res.Out);
        Assert.True(Directory.Exists(dataDir));
    }

    [Fact]
    public async Task Serve_rejects_an_invalid_port()
    {
        using var dirs = new TempDirs();

        var res = await Cli.RunAsync(Cli.Offline(dirs), ["serve", "--port", "70000"]);

        Assert.Equal(2, res.ExitCode);
    }

    private static async Task<HealthDto> PollHealthAsync(string server, Task<CliResult> serve)
    {
        using var http = new HttpClient { BaseAddress = new Uri(server) };
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            if (serve.IsCompleted)
            {
                var res = await serve;
                Assert.Fail($"serve è terminato: exit {res.ExitCode} {res.Error}");
            }
            try
            {
                return (await http.GetFromJsonAsync<HealthDto>(Routes.Health, TeamJson.Options))!;
            }
            catch (HttpRequestException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }
        }
    }
}
