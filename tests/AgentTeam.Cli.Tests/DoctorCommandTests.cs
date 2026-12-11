using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests;

/// <summary>`team doctor` (specs/005 contracts/cli.md, FR-020): the checks, with a fake PATH and fake `--version` output.</summary>
public class DoctorCommandTests
{
    /// <summary>A PATH with the given executables and the `--version` output of each.</summary>
    sealed class FakeProbe(Dictionary<string, (string Path, string? Version)> found) : ICliProbe
    {
        public List<string> VersionsRead { get; } = [];

        public string? Find(string executable) => found.TryGetValue(executable, out var f) ? f.Path : null;

        public Task<string?> ReadVersionAsync(string path, CancellationToken ct)
        {
            VersionsRead.Add(path);
            return Task.FromResult(found.Values.FirstOrDefault(f => f.Path == path).Version);
        }
    }

    static FakeProbe Probe(string? claude = "2.1.341 (Claude Code)", string? copilot = "GitHub Copilot CLI 1.0.117.", bool pwsh = false)
    {
        var found = new Dictionary<string, (string, string?)>();
        if (claude is not null)
            found["claude"] = ("/usr/bin/claude", claude == "-" ? null : claude);
        if (copilot is not null)
            found["copilot"] = ("/usr/bin/copilot", copilot == "-" ? null : copilot);
        if (pwsh)
            found["pwsh"] = ("C:/pwsh/pwsh.exe", "PowerShell 7.6.0");
        return new FakeProbe(found);
    }

    static AgentSpec Agent(string name, string cli, PermissionProfile profile = PermissionProfile.Ask, string[]? allow = null) => new()
    {
        Name = name,
        Role = "dev",
        Cli = cli,
        Workdir = "/work/shop",
        Permissions = profile,
        Allow = allow ?? [],
    };

    [Fact]
    public async Task Both_clis_found_and_recent_every_agent_can_start()
    {
        var report = await Doctor.CheckAsync([Agent("be-dev", "claude"), Agent("fe-dev", "copilot")], Probe(), windows: false, CancellationToken.None);

        Assert.Equal([
            new CliCheck("claude", "/usr/bin/claude", "2.1.341", "2.1.0", true, null),
            new CliCheck("copilot", "/usr/bin/copilot", "1.0.117", "1.0.100", true, null),
        ], report.Clis);
        Assert.Equal([new AgentCheck("be-dev", "claude", true, null), new AgentCheck("fe-dev", "copilot", true, null)], report.Agents);
        Assert.True(report.AllAgentsCanStart);
    }

    [Fact]
    public async Task A_missing_cli_stops_its_agents_only()
    {
        var report = await Doctor.CheckAsync([Agent("be-dev", "claude"), Agent("fe-dev", "copilot")], Probe(copilot: null), false, CancellationToken.None);

        var copilot = report.Clis.Single(c => c.Cli == "copilot");
        Assert.False(copilot.Ok);
        Assert.Null(copilot.Path);
        Assert.Equal("not found on PATH", copilot.Problem);
        Assert.True(report.Agents.Single(a => a.Name == "be-dev").CanStart);
        Assert.Equal(new AgentCheck("fe-dev", "copilot", false, "copilot: not found on PATH"), report.Agents.Single(a => a.Name == "fe-dev"));
        Assert.False(report.AllAgentsCanStart);
    }

    [Fact]
    public async Task A_cli_older_than_the_minimum_is_not_ok()
    {
        var report = await Doctor.CheckAsync([Agent("be-dev", "claude")], Probe(claude: "2.0.99 (Claude Code)"), false, CancellationToken.None);

        var claude = report.Clis.Single(c => c.Cli == "claude");
        Assert.False(claude.Ok);
        Assert.Equal("2.0.99", claude.Version);
        Assert.Equal("version 2.0.99 is older than the minimum 2.1.0", claude.Problem);
        Assert.Equal("claude: version 2.0.99 is older than the minimum 2.1.0", report.Agents.Single().Reason);
    }

    [Fact]
    public async Task An_unreadable_version_is_not_ok()
    {
        var report = await Doctor.CheckAsync([], Probe(claude: "-"), false, CancellationToken.None);

        var claude = report.Clis.Single(c => c.Cli == "claude");
        Assert.False(claude.Ok);
        Assert.Equal("/usr/bin/claude", claude.Path);
        Assert.Null(claude.Version);
        Assert.Equal("cannot read its version (claude --version)", claude.Problem);
    }

    [Fact]
    public async Task Clis_are_checked_even_without_agents_and_versions_read_once()
    {
        var probe = Probe();

        var report = await Doctor.CheckAsync([Agent("a", "claude"), Agent("b", "claude")], probe, false, CancellationToken.None);

        Assert.Equal(2, report.Clis.Count);
        Assert.Equal(["/usr/bin/claude", "/usr/bin/copilot"], probe.VersionsRead);
    }

    [Fact]
    public async Task An_agent_the_adapter_rejects_cannot_start()
    {
        var report = await Doctor.CheckAsync([Agent("fe-dev", "copilot", allow: ["Bash(git:*)"]), Agent("x", "claude", PermissionProfile.Trusted)],
            Probe(), false, CancellationToken.None);

        Assert.StartsWith("allow[0]: 'Bash(git:*)' is not a rule team permit can match", report.Agents[0].Reason, StringComparison.Ordinal);
        Assert.Equal("acceptRisk: the trusted profile requires acceptRisk: true", report.Agents[1].Reason);
    }

    [Fact]
    public async Task An_unknown_cli_cannot_start()
    {
        var report = await Doctor.CheckAsync([Agent("x", "codex")], Probe(), false, CancellationToken.None);

        Assert.Equal(new AgentCheck("x", "codex", false, "no adapter for cli 'codex' (supported: claude, copilot)"), report.Agents.Single());
    }

    [Theory]
    [InlineData(PermissionProfile.Ask, false, false, "copilot: pwsh not found on PATH (the Copilot permission hook runs in PowerShell on Windows)")]
    [InlineData(PermissionProfile.Edits, false, false, "copilot: pwsh not found on PATH (the Copilot permission hook runs in PowerShell on Windows)")]
    [InlineData(PermissionProfile.Ask, true, true, null)]
    [InlineData(PermissionProfile.ReadOnly, false, true, null)]
    public async Task On_windows_copilot_agents_with_permit_need_pwsh(PermissionProfile profile, bool pwsh, bool canStart, string? reason)
    {
        var report = await Doctor.CheckAsync([Agent("fe-dev", "copilot", profile)], Probe(pwsh: pwsh), windows: true, CancellationToken.None);

        Assert.Equal(new AgentCheck("fe-dev", "copilot", canStart, reason), report.Agents.Single());
    }

    [Fact]
    public async Task Pwsh_is_not_needed_outside_windows()
    {
        var report = await Doctor.CheckAsync([Agent("fe-dev", "copilot")], Probe(pwsh: false), windows: false, CancellationToken.None);

        Assert.True(report.Agents.Single().CanStart);
    }

    [Fact]
    public void Text_report_lists_clis_then_agents()
    {
        var report = new DoctorReport(
            [new CliCheck("claude", "/usr/bin/claude", "2.1.341", "2.1.0", true, null),
             new CliCheck("copilot", null, null, "1.0.100", false, "not found on PATH")],
            [new AgentCheck("be-dev", "claude", true, null), new AgentCheck("fe-dev", "copilot", false, "copilot: not found on PATH")]);

        Assert.Equal([
            "claude    ok       2.1.341 (minimum 2.1.0)  /usr/bin/claude",
            "copilot   problem  not found on PATH (minimum 1.0.100)",
            "",
            "be-dev    claude   can start",
            "fe-dev    copilot  cannot start: copilot: not found on PATH",
        ], Doctor.Format(report));
    }

    [Fact]
    public void Text_report_without_agents_says_how_to_add_them()
    {
        var report = new DoctorReport([new CliCheck("claude", "/usr/bin/claude", "2.1.341", "2.1.0", true, null)], []);

        Assert.Equal("No agents: create .team/agents.json (see `team up --help`).", Doctor.Format(report)[^1]);
    }
}
