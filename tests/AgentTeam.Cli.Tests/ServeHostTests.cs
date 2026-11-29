using System.Globalization;
using System.Runtime.InteropServices;

namespace AgentTeam.Cli.Tests;

/// <summary>`team serve --host` and the data folder check (specs/003 contracts/cli.md).</summary>
public class ServeHostTests
{
    [Fact]
    public async Task Default_host_is_loopback_and_prints_no_warning()
    {
        var (res, health) = await ServeAndStopAsync([]);

        Assert.Equal("ok", health);
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("listening on http://127.0.0.1:", res.Out);
        Assert.DoesNotContain("warning", res.Error);
    }

    [Fact]
    public async Task Any_address_answers_on_loopback_and_warns_on_stderr()
    {
        var (res, health) = await ServeAndStopAsync(["--host", "0.0.0.0"]);

        Assert.Equal("ok", health);
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("listening on http://0.0.0.0:", res.Out);
        Assert.StartsWith("warning: listening on 0.0.0.0", res.Error);
        Assert.Contains("need no token", res.Error);
        Assert.Contains("not encrypted", res.Error);
        Assert.Contains("-p 127.0.0.1:5199:5199", res.Error);
        Assert.DoesNotContain("warning", res.Out);
    }

    [Theory]
    [InlineData("localhost", "http://localhost:", "127.0.0.1")]
    [InlineData("127.0.0.1", "http://127.0.0.1:", "127.0.0.1")]
    [InlineData("::1", "http://[::1]:", "[::1]")]
    public async Task Loopback_addresses_print_no_warning(string host, string shown, string reachAt)
    {
        var (res, health) = await ServeAndStopAsync(["--host", host], reachAt);

        Assert.Equal("ok", health);
        Assert.Contains($"listening on {shown}", res.Out);
        Assert.DoesNotContain("warning", res.Error);
    }

    [Theory]
    [InlineData("not an ip")]
    [InlineData("example.com")]
    [InlineData("999.1.1.1")]
    public async Task Invalid_host_is_a_validation_error(string host)
    {
        using var dirs = new TempDirs();

        var res = await Cli.RunAsync(Cli.Offline(dirs), ["serve", "--host", host, "--json"]);

        Assert.Equal(2, res.ExitCode);
        Assert.Contains("\"validation_error\"", res.Out);
        Assert.Contains("\"host\"", res.Out);
    }

    [Fact]
    public async Task A_data_folder_that_cannot_be_written_stops_the_server_naming_it()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions");
            return;
        }
        Assert.SkipWhen(geteuid() == 0, "root can write anywhere");
        using var dirs = new TempDirs();
        var locked = dirs.NewDir("locked");
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var res = await Cli.RunAsync(Cli.Offline(dirs), ["serve", "--port", WaitCommandTests.ClosedPort().ToString(CultureInfo.InvariantCulture), "--data-dir", locked]);

            Assert.Equal(2, res.ExitCode);
            Assert.StartsWith("error[validation_error]", res.Error);
            Assert.Contains(locked, res.Error);
            Assert.Contains("not writable", res.Error);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [DllImport("libc")]
    private static extern uint geteuid();

    private static async Task<(CliResult Res, string Health)> ServeAndStopAsync(string[] extra, string reachAt = "127.0.0.1")
    {
        using var dirs = new TempDirs();
        var port = WaitCommandTests.ClosedPort();
        using var cts = new CancellationTokenSource();
        string[] args = ["serve", "--port", port.ToString(CultureInfo.InvariantCulture), "--data-dir", Path.Combine(dirs.Root, "data"), .. extra];
        var serve = Cli.RunAsync(Cli.Offline(dirs), args, cts.Token);
        var health = await ServeCommandTests.PollHealthAsync($"http://{reachAt}:{port}", serve);
        await cts.CancelAsync();
        return (await serve.WaitAsync(TimeSpan.FromSeconds(10)), health.Status);
    }
}
