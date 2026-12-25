using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace AgentTeam.Distribution.Tests;

/// <summary>
/// The self-contained executable of the current platform (specs/003 US1, SC-002, SC-003), published once by
/// scripts/publish-binaries.sh and run with an environment that has no .NET. Gated by AGENT_TEAM_DIST_TESTS.
/// </summary>
public sealed class BinaryTests(BinaryTests.Published published) : IClassFixture<BinaryTests.Published>
{
    public const string Version = "0.0.0-disttest.1";

    [Fact]
    public async Task Version_prints_the_published_version_quickly_without_dotnet()
    {
        var exe = published.Require();
        await RunAsync(exe, ["--version"]); // warm-up: the first start of a single file pays for its extraction

        // Fast and without dotnet: the best of 3 runs under 2 s. One slow run on a shared CI runner is noise
        // (1.137 s once on GitHub's runner); a binary that needs a runtime or a JIT warm-up of seconds fails every run.
        var runs = new List<TimeSpan>();
        for (var i = 0; i < 3; i++)
        {
            var res = await RunAsync(exe, ["--version"]);
            Assert.Equal(0, res.ExitCode);
            Assert.Equal(Version, res.Out.Trim());
            runs.Add(res.Elapsed);
        }

        Assert.True(runs.Min() < TimeSpan.FromSeconds(2), string.Join(", ", runs));
    }

    /// <summary>
    /// The size of team-linux-x64 on main 7d37c47 (before Terminal.Gui), measured with this same publish on
    /// 2026-12-17: 54,862,033 bytes; with Terminal.Gui 2.6.0 it was 57,059,412 (+2.1 MiB). 006 plan constraint: the
    /// console may add at most <see cref="MaxGrowth"/>.
    /// </summary>
    public const long BaselineLinuxX64Bytes = 54_862_033;

    public const long MaxGrowth = 5L * 1024 * 1024;

    [Fact]
    public async Task The_linux_x64_single_file_grows_at_most_5_MB_and_still_runs()
    {
        // 006 T004: Terminal.Gui (team console) must not bloat the binary (research R1 measured +2.3 MB).
        var exe = published.Require();
        Assert.SkipUnless(published.Rid == "linux-x64", "the baseline is measured for linux-x64");
        var size = new FileInfo(exe).Length;

        var res = await RunAsync(exe, ["--version"]);

        Assert.Equal(0, res.ExitCode);
        Assert.True(size <= BaselineLinuxX64Bytes + MaxGrowth,
            $"team-linux-x64 is {size} bytes, baseline {BaselineLinuxX64Bytes}, growth {size - BaselineLinuxX64Bytes} > {MaxGrowth}");
    }

    [Fact]
    public async Task Serve_health_and_init_work_from_the_single_file()
    {
        var exe = published.Require();
        var work = Directory.CreateTempSubdirectory("agent-team-bin-").FullName;
        var port = FreePort();
        var url = $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}";
        var psi = new System.Diagnostics.ProcessStartInfo(exe)
        {
            WorkingDirectory = work,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "serve", "--port", port.ToString(CultureInfo.InvariantCulture), "--data-dir", Path.Combine(work, "project", ".agent-team") })
        {
            psi.ArgumentList.Add(a);
        }
        Clean(psi.Environment, work);
        using var serve = System.Diagnostics.Process.Start(psi)!;
        try
        {
            Repo.Result health = null!;
            for (var i = 0; i < 100; i++)
            {
                health = await RunAsync(exe, ["health", "--server", url], work);
                if (health.ExitCode == 0)
                {
                    break;
                }
                await Task.Delay(100);
            }
            var project = Directory.CreateDirectory(Path.Combine(work, "project")).FullName;
            var init = await RunAsync(exe, ["--server", url, "init", "--name", "demo"], project);
            var board = await RunAsync(exe, ["board", "--web", "--no-open"], project);

            Assert.True(health.ExitCode == 0, health.Error);
            Assert.Contains($"server {Version}", health.Out);
            Assert.True(init.ExitCode == 0, init.Error);
            Assert.True(File.Exists(Path.Combine(project, ".team", "config.json")));
            Assert.True(board.ExitCode == 0, board.Error);
            using var http = new HttpClient();
            var link = System.Text.RegularExpressions.Regex.Match(board.Out, @"http://\S+").Value;
            var page = await http.GetAsync(link.Split('#')[0]);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }
        finally
        {
            serve.Kill(entireProcessTree: true);
            await serve.WaitForExitAsync();
        }
    }

    [Fact]
    public async Task Install_sh_installs_the_published_executable()
    {
        var exe = published.Require();
        Assert.SkipWhen(OperatingSystem.IsWindows(), "install.sh is for Linux, macOS and WSL");
        var home = Directory.CreateTempSubdirectory("agent-team-bin-home-").FullName;
        var release = Directory.CreateDirectory(Path.Combine(home, "releases", "download", "v" + Version)).FullName;
        foreach (var file in Directory.GetFiles(Path.GetDirectoryName(exe)!))
        {
            File.Copy(file, Path.Combine(release, Path.GetFileName(file)));
        }

        var res = await Repo.RunAsync("sh", [Path.Combine(Repo.Root, "install.sh"), Version], cwd: home, cleanEnv: true, env: new Dictionary<string, string?>
        {
            ["HOME"] = home,
            ["PATH"] = "/usr/bin:/bin",
            ["AGENT_TEAM_RELEASE_URL"] = "file://" + Path.Combine(home, "releases"),
        });

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.Contains($"Installed team {Version}", res.Out);
    }

    private static Task<Repo.Result> RunAsync(string exe, string[] args, string? cwd = null)
    {
        var home = cwd ?? Path.GetTempPath();
        return Repo.RunAsync(exe, args, cwd: home, cleanEnv: true, env: CleanEnv(home), timeout: TimeSpan.FromSeconds(60));
    }

    private static Dictionary<string, string?> CleanEnv(string home)
    {
        var env = new Dictionary<string, string?>
        {
            ["HOME"] = home,
            ["USERPROFILE"] = home,
            ["PATH"] = OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("SystemRoot") + @"\System32" : "/usr/bin:/bin",
            ["AGENT_TEAM_HOME"] = Path.Combine(home, ".agent-team"),
        };
        foreach (var keep in new[] { "SystemRoot", "TEMP", "TMP", "LOCALAPPDATA", "APPDATA" })
        {
            if (Environment.GetEnvironmentVariable(keep) is { } v)
            {
                env[keep] = v;
            }
        }
        return env;
    }

    private static void Clean(IDictionary<string, string?> target, string home)
    {
        target.Clear();
        foreach (var (k, v) in CleanEnv(home))
        {
            target[k] = v;
        }
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>Publishes the executable of the current platform once for the class.</summary>
    public sealed class Published : IAsyncLifetime
    {
        private string? exe;
        private string? skip;

        /// <summary>The runtime identifier published (e.g. linux-x64).</summary>
        public string? Rid { get; private set; }

        public string Require()
        {
            Gate.Check(Gate.BinaryVariable, () => skip);
            return exe!;
        }

        public async ValueTask InitializeAsync()
        {
            if (Environment.GetEnvironmentVariable(Gate.BinaryVariable) == "skip")
            {
                return;
            }
            var rid = (OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux") + "-" +
                      (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");
            Rid = rid;
            var dist = Directory.CreateTempSubdirectory("agent-team-dist-").FullName;
            var res = await Repo.RunAsync("bash", [Path.Combine(Repo.Root, "scripts", "publish-binaries.sh"), Version, rid],
                env: new Dictionary<string, string?> { ["AGENT_TEAM_DIST_DIR"] = dist }, timeout: TimeSpan.FromMinutes(10));
            var path = Path.Combine(dist, $"team-{rid}" + (OperatingSystem.IsWindows() ? ".exe" : ""));
            if (res.ExitCode != 0 || !File.Exists(path))
            {
                skip = $"publish-binaries.sh failed (exit {res.ExitCode}): {res.Error}{res.Out}";
                return;
            }
            exe = path;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
