using System.Security.Cryptography;
using System.Text;

namespace AgentTeam.Distribution.Tests;

/// <summary>
/// install.sh against a local folder laid out like GitHub release URLs (specs/003 contracts/distribution.md), with
/// `uname` replaced by a stub so that every platform can be simulated. The "executables" are small shell scripts.
/// </summary>
public sealed class InstallScriptTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("agent-team-install-").FullName;

    public InstallScriptTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "install.sh is for Linux, macOS and WSL");
        Home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
        Stubs = Directory.CreateDirectory(Path.Combine(root, "stubs")).FullName;
        Releases = Path.Combine(root, "releases");
        File.WriteAllText(Path.Combine(Stubs, "uname"),
            "#!/bin/sh\ncase \"$1\" in -s) echo \"$FAKE_OS\" ;; -m) echo \"$FAKE_ARCH\" ;; *) echo \"$FAKE_OS\" ;; esac\n");
        File.SetUnixFileMode(Path.Combine(Stubs, "uname"), (UnixFileMode)0b111_101_101);
        Publish("latest/download", "0.2.0");
        Publish("download/v0.1.9", "0.1.9");
    }

    private string Home { get; }
    private string Stubs { get; }
    private string Releases { get; }
    private string DefaultDir => Path.Combine(Home, ".local", "bin");
    private string Installed => Path.Combine(DefaultDir, "team");

    public static TheoryData<string, string, string> Platforms => new()
    {
        { "Linux", "x86_64", "linux-x64" },
        { "Linux", "amd64", "linux-x64" },
        { "Linux", "aarch64", "linux-arm64" },
        { "Linux", "arm64", "linux-arm64" },
        { "Darwin", "x86_64", "osx-x64" },
        { "Darwin", "arm64", "osx-arm64" },
    };

    [Fact]
    public async Task Installs_the_latest_release_in_the_user_folder()
    {
        var res = await InstallAsync();

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.True(File.Exists(Installed));
        Assert.True(File.GetUnixFileMode(Installed).HasFlag(UnixFileMode.UserExecute));
        Assert.Contains("# linux-x64", File.ReadAllText(Installed));
        Assert.Contains($"Installed team 0.2.0 in {DefaultDir}", res.Out);
    }

    [Theory]
    [MemberData(nameof(Platforms))]
    public async Task Picks_the_executable_of_the_platform(string os, string arch, string rid)
    {
        var res = await InstallAsync(os: os, arch: arch);

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.Contains($"# {rid}\n", File.ReadAllText(Installed));
    }

    [Theory]
    [InlineData("Linux", "i686")]
    [InlineData("Linux", "armv7l")]
    [InlineData("FreeBSD", "amd64")]
    public async Task An_unsupported_platform_stops_with_the_supported_list(string os, string arch)
    {
        var res = await InstallAsync(os: os, arch: arch);

        Assert.Equal(1, res.ExitCode);
        Assert.StartsWith("install.sh: ", res.Error);
        Assert.Contains("unsupported", res.Error);
        Assert.Contains("linux-x64, linux-arm64, osx-x64, osx-arm64", res.Error);
        Assert.Contains("install.ps1", res.Error);
        Assert.False(File.Exists(Installed));
    }

    [Theory]
    [InlineData("0.1.9")]
    [InlineData("v0.1.9")]
    public async Task Installs_the_version_given_as_argument(string version)
    {
        var res = await InstallAsync(args: [version]);

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.Contains("Installed team 0.1.9", res.Out);
    }

    [Fact]
    public async Task Installs_the_version_given_in_the_variable_and_the_argument_wins()
    {
        var fromVariable = await InstallAsync(env: new() { ["AGENT_TEAM_VERSION"] = "0.1.9" });
        var argumentWins = await InstallAsync(args: ["0.1.9"], env: new() { ["AGENT_TEAM_VERSION"] = "9.9.9" });

        Assert.Contains("Installed team 0.1.9", fromVariable.Out);
        Assert.Contains("Installed team 0.1.9", argumentWins.Out);
    }

    [Fact]
    public async Task Works_when_piped_to_sh_as_in_the_readme()
    {
        var script = await File.ReadAllTextAsync(Path.Combine(Repo.Root, "install.sh"));

        var res = await Repo.RunAsync("sh", ["-s", "--", "0.1.9"], cwd: root, env: Env(), stdin: script);

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.Contains("Installed team 0.1.9", res.Out);
    }

    [Fact]
    public async Task A_checksum_mismatch_installs_nothing_and_keeps_the_old_team()
    {
        Directory.CreateDirectory(DefaultDir);
        await File.WriteAllTextAsync(Installed, "old");
        await File.WriteAllTextAsync(Path.Combine(Releases, "latest/download/SHA256SUMS"),
            $"{new string('0', 64)}  team-linux-x64\n");

        var res = await InstallAsync();

        Assert.Equal(1, res.ExitCode);
        Assert.Contains("checksum", res.Error);
        Assert.Equal("old", await File.ReadAllTextAsync(Installed));
        Assert.Equal(["team"], Directory.GetFiles(DefaultDir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_missing_checksum_line_installs_nothing()
    {
        await File.WriteAllTextAsync(Path.Combine(Releases, "latest/download/SHA256SUMS"), "");

        var res = await InstallAsync();

        Assert.Equal(1, res.ExitCode);
        Assert.Contains("checksum", res.Error);
        Assert.False(File.Exists(Installed));
    }

    [Fact]
    public async Task A_missing_release_names_the_version_and_the_url()
    {
        var res = await InstallAsync(args: ["7.7.7"]);

        Assert.Equal(1, res.ExitCode);
        Assert.Contains("7.7.7", res.Error);
        Assert.Contains("download/v7.7.7/team-linux-x64", res.Error);
        Assert.False(File.Exists(Installed));
    }

    [Fact]
    public async Task Replaces_an_existing_installation()
    {
        await InstallAsync(args: ["0.1.9"]);

        var res = await InstallAsync();

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.Contains("echo 0.2.0", await File.ReadAllTextAsync(Installed));
        Assert.Equal(["team"], Directory.GetFiles(DefaultDir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Prints_the_path_hint_only_when_the_folder_is_not_on_path()
    {
        var notOnPath = await InstallAsync();
        var onPath = await InstallAsync(path: $"{Stubs}:{DefaultDir}:/usr/bin:/bin");

        Assert.Contains($"export PATH=\"{DefaultDir}:$PATH\"", notOnPath.Out);
        Assert.DoesNotContain("export PATH", onPath.Out);
    }

    [Fact]
    public async Task Prints_the_next_steps()
    {
        var res = await InstallAsync();

        Assert.Contains("docker compose up -d", res.Out);
        Assert.Contains("team serve", res.Out);
        Assert.Contains("team init", res.Out);
    }

    [Fact]
    public async Task Honours_a_custom_install_folder_and_creates_it()
    {
        var custom = Path.Combine(root, "custom", "bin");

        var res = await InstallAsync(env: new() { ["AGENT_TEAM_INSTALL_DIR"] = custom });

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.True(File.Exists(Path.Combine(custom, "team")));
    }

    [Fact]
    public async Task A_folder_that_cannot_be_written_is_an_error_naming_it()
    {
        Assert.SkipWhen(Environment.UserName == "root", "root can write anywhere");
        var locked = Directory.CreateDirectory(Path.Combine(root, "locked")).FullName;
        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var res = await InstallAsync(env: new() { ["AGENT_TEAM_INSTALL_DIR"] = locked });

            Assert.Equal(1, res.ExitCode);
            Assert.Contains(locked, res.Error);
            Assert.Contains("not writable", res.Error);
        }
        finally
        {
            File.SetUnixFileMode(locked, (UnixFileMode)0b111_101_101);
        }
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    private Task<Repo.Result> InstallAsync(string os = "Linux", string arch = "x86_64", string[]? args = null,
        Dictionary<string, string?>? env = null, string? path = null)
    {
        var vars = Env(os, arch, path);
        foreach (var (k, v) in env ?? [])
        {
            vars[k] = v;
        }
        return Repo.RunAsync("sh", [Path.Combine(Repo.Root, "install.sh"), .. args ?? []], cwd: root, env: vars, cleanEnv: true);
    }

    private Dictionary<string, string?> Env(string os = "Linux", string arch = "x86_64", string? path = null) => new()
    {
        ["HOME"] = Home,
        ["PATH"] = path ?? $"{Stubs}:/usr/bin:/bin",
        ["FAKE_OS"] = os,
        ["FAKE_ARCH"] = arch,
        ["AGENT_TEAM_RELEASE_URL"] = "file://" + Releases,
    };

    /// <summary>One release folder: an "executable" per platform that prints its version, and SHA256SUMS.</summary>
    private void Publish(string folder, string version)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Releases, folder)).FullName;
        var sums = new StringBuilder();
        foreach (var rid in new[] { "linux-x64", "linux-arm64", "osx-x64", "osx-arm64" })
        {
            var body = $"#!/bin/sh\n# {rid}\necho {version}\n";
            File.WriteAllText(Path.Combine(dir, $"team-{rid}"), body);
            sums.Append(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)))).Append($"  team-{rid}\n");
        }
        File.WriteAllText(Path.Combine(dir, "SHA256SUMS"), sums.ToString());
    }
}
