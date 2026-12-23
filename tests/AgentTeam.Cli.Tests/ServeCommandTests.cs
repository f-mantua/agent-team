using System.Net.Http.Json;
using AgentTeam.Cli.Commands;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class ServeCommandTests
{
    [Fact]
    public async Task Serve_listens_on_loopback_and_stops_on_cancel()
    {
        using var dirs = new TempDirs();
        var port = WaitCommandTests.ClosedPort();
        var dataDir = dirs.DataDir;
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
    public async Task Stopping_serve_ends_a_pending_wait_quickly_with_server_unreachable()
    {
        using var dirs = new TempDirs();
        var port = WaitCommandTests.ClosedPort();
        using var cts = new CancellationTokenSource();
        var serve = Cli.RunAsync(Cli.Offline(dirs), ["serve", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture), "--data-dir", dirs.DataDir], cts.Token);
        var server = $"http://127.0.0.1:{port}";
        await PollHealthAsync(server, serve);
        await Cli.RunAsync(Cli.Offline(dirs), ["--server", server, "init", "--name", "shop"]);
        var invitation = await Cli.RunAsync(Cli.Offline(dirs), ["invite", "tester", "--role", "tester"]);
        Assert.Equal(0, (await Cli.RunAsync(Cli.Offline(dirs) with { In = new StringReader(invitation.Out) },
            ["join", "tester", "--role", "tester", "--invite-stdin"])).ExitCode);
        var wait = Cli.RunAsync(Cli.Offline(dirs), ["--as", "tester", "wait", "--timeout", "600"]);
        await Task.Delay(500);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        cts.Cancel();
        var served = await serve.WaitAsync(TimeSpan.FromSeconds(15));
        var waited = await wait.WaitAsync(TimeSpan.FromSeconds(15));

        // T-20: kept at ShutdownTimeout + 1 s on purpose, a wider bound would no longer tell an open wait ended by the
        // stop from one that holds the shutdown until the timeout.
        Assert.True(watch.Elapsed < ServeCommand.ShutdownTimeout + TimeSpan.FromSeconds(1),
            $"serve and the open wait ended {watch.Elapsed} after the stop (shutdown timeout {ServeCommand.ShutdownTimeout})");
        Assert.Equal(0, served.ExitCode);
        Assert.Equal(20, waited.ExitCode);
        Assert.StartsWith("error[server_unreachable]", waited.Error);
    }

    [Fact]
    public async Task Serve_rejects_an_invalid_port()
    {
        using var dirs = new TempDirs();

        var res = await Cli.RunAsync(Cli.Offline(dirs), ["serve", "--port", "70000"]);

        Assert.Equal(2, res.ExitCode);
    }

    internal static async Task<HealthDto> PollHealthAsync(string server, Task<CliResult> serve)
    {
        using var http = new HttpClient { BaseAddress = new Uri(server) };
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            if (serve.IsCompleted)
            {
                var res = await serve;
                Assert.Fail($"serve exited: exit {res.ExitCode} {res.Error}");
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
