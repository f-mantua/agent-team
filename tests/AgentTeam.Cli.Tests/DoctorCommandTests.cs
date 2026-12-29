using System.Text.Json;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.FakeCli;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests;

/// <summary>`team doctor` (specs/005 contracts/cli.md, FR-020): the checks, with a fake PATH and fake `--version` output.</summary>
public sealed class DoctorCommandTests : IDisposable
{
    /// <summary>The agents' folder, with a current TEAM.md (T-48: a missing or old one is a warning).</summary>
    readonly TempDirs work = new();

    public DoctorCommandTests() => WriteCurrentTeamMd(work.Project);

    public void Dispose() => work.Dispose();

    static void WriteCurrentTeamMd(string folder) => File.WriteAllText(Path.Combine(folder, TeamFile.Name), TeamFile.Template());

    /// <summary>A PATH with the given executables and the `--version` output of each.</summary>
    sealed class FakeProbe(Dictionary<string, (string Path, string? Version)> found) : ICliProbe
    {
        public List<string> VersionsRead { get; } = [];

        public string? Find(string executable) => found.TryGetValue(executable, out var f) ? f.Path : null;

        public FakeProbe With(string executable, string path)
        {
            found[executable] = (path, null);
            return this;
        }

        public FakeProbe Without(string executable)
        {
            found.Remove(executable);
            return this;
        }

        public Task<string?> ReadVersionAsync(string path, CancellationToken ct)
        {
            VersionsRead.Add(path);
            return Task.FromResult(found.Values.FirstOrDefault(f => f.Path == path).Version);
        }
    }

    static FakeProbe Probe(string? claude = "2.1.341 (Claude Code)", string? copilot = "GitHub Copilot CLI 1.0.117.", bool pwsh = false,
        string? codex = "codex-cli 0.178.0")
    {
        var found = new Dictionary<string, (string, string?)>();
        if (codex is not null)
            found["codex"] = ("/usr/bin/codex", codex == "-" ? null : codex);
        if (claude is not null)
            found["claude"] = ("/usr/bin/claude", claude == "-" ? null : claude);
        if (copilot is not null)
            found["copilot"] = ("/usr/bin/copilot", copilot == "-" ? null : copilot);
        if (pwsh)
            found["pwsh"] = ("C:/pwsh/pwsh.exe", "PowerShell 7.6.0");
        found["setsid"] = ("/usr/bin/setsid", null);
        return new FakeProbe(found);
    }

    AgentSpec Agent(string name, string cli, PermissionProfile profile = PermissionProfile.Ask, string[]? allow = null) => new()
    {
        Name = name,
        Role = "dev",
        Cli = cli,
        Workdir = work.Project,
        Permissions = profile,
        Allow = allow ?? [],
    };

    [Fact]
    public async Task A_batch_launcher_is_reported_and_never_run()
    {
        // PR #14 second review (item 2): .cmd/.bat would need cmd.exe, whose quoting makes arguments injectable.
        var probe = new FakeProbe(new() { ["claude"] = ("/usr/bin/claude", "2.1.341 (Claude Code)"), ["copilot"] = (@"C:\npm\copilot.CMD", "1.0.117") });

        var report = await Doctor.CheckAsync([Agent("fe-dev", "copilot")], probe, windows: true, CancellationToken.None);

        var copilot = report.Clis.Single(c => c.Cli == "copilot");
        Assert.False(copilot.Ok);
        Assert.Equal(@"batch launcher C:\npm\copilot.CMD is not supported; install the native executable", copilot.Problem);
        Assert.DoesNotContain(@"C:\npm\copilot.CMD", probe.VersionsRead);
        Assert.False(report.AllAgentsCanStart);
    }

    [Fact]
    public async Task Both_clis_found_and_recent_every_agent_can_start()
    {
        var report = await Doctor.CheckAsync([Agent("be-dev", "claude"), Agent("fe-dev", "copilot")], Probe(), windows: false, CancellationToken.None);

        Assert.Equal([
            new CliCheck("claude", "/usr/bin/claude", "2.1.341", "2.1.0", true, null),
            new CliCheck("copilot", "/usr/bin/copilot", "1.0.117", "1.0.100", true, null),
            new CliCheck("codex", "/usr/bin/codex", "0.178.0", "0.178.0", true, null),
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

        Assert.Equal(3, report.Clis.Count);
        Assert.Equal(["/usr/bin/claude", "/usr/bin/copilot", "/usr/bin/codex"], probe.VersionsRead);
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
        var report = await Doctor.CheckAsync([Agent("x", "gemini")], Probe(), false, CancellationToken.None);

        Assert.Equal(new AgentCheck("x", "gemini", false, "no adapter for cli 'gemini' (supported: claude, copilot, codex)"), report.Agents.Single());
    }

    [Fact]
    public async Task A_codex_agent_starts_when_codex_is_found_and_recent_enough()
    {
        var ok = await Doctor.CheckAsync([Agent("qa", "codex", PermissionProfile.Edits)], Probe(), false, CancellationToken.None);
        var old = await Doctor.CheckAsync([Agent("qa", "codex", PermissionProfile.Edits)], Probe(codex: "codex-cli 0.177.9"), false, CancellationToken.None);
        var missing = await Doctor.CheckAsync([Agent("qa", "codex", PermissionProfile.Edits)], Probe(codex: null), false, CancellationToken.None);
        var unreadable = await Doctor.CheckAsync([Agent("qa", "codex", PermissionProfile.Edits)], Probe(codex: "-"), false, CancellationToken.None);

        Assert.Equal(new AgentCheck("qa", "codex", true, null), ok.Agents.Single());
        Assert.Equal("codex: version 0.177.9 is older than the minimum 0.178.0", old.Agents.Single().Reason);
        Assert.Equal("codex: not found on PATH", missing.Agents.Single().Reason);
        Assert.Equal("codex: cannot read its version (codex --version)", unreadable.Agents.Single().Reason);
    }

    [Fact]
    public async Task A_codex_agent_with_ask_cannot_start_because_read_only_has_no_network()
    {
        var report = await Doctor.CheckAsync([Agent("qa", "codex")], Probe(), false, CancellationToken.None);

        Assert.Equal("permissions: codex agents need permissions edits or trusted: in Codex read-only mode the team CLI cannot reach the server",
            report.Agents.Single().Reason);
    }

    [Fact]
    public async Task A_codex_agent_with_deny_rules_cannot_start()
    {
        var agent = Agent("qa", "codex", PermissionProfile.Edits) with { Deny = ["shell(git push)"] };

        var report = await Doctor.CheckAsync([agent], Probe(), false, CancellationToken.None);

        Assert.StartsWith("deny[0]: Codex cannot enforce deny rules", report.Agents.Single().Reason, StringComparison.Ordinal);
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

    [Theory]
    [InlineData(true, true, "setsid")]
    [InlineData(false, true, "perl")]
    [InlineData(false, false, "missing")]
    public async Task Process_isolation_is_setsid_or_perl_and_without_both_no_agent_can_start(bool setsid, bool perl, string expected)
    {
        // Architect (T-12 a): turns run in their own process group through setsid, else perl.
        var probe = Probe();
        if (!setsid)
            probe.Without("setsid");
        if (perl)
            probe.With("perl", "/usr/bin/perl");

        var report = await Doctor.CheckAsync([Agent("be-dev", "claude")], probe, windows: false, CancellationToken.None);

        Assert.Equal(expected, report.Isolation);
        Assert.Contains($"process isolation: {expected}", Doctor.Format(report));
        Assert.Equal(expected != "missing", report.AllAgentsCanStart);
        if (expected == "missing")
            Assert.Equal("process isolation missing: install setsid (util-linux) or perl", report.Agents.Single().Reason);
    }

    [Fact]
    public async Task On_windows_there_is_no_process_isolation_line()
    {
        var report = await Doctor.CheckAsync([Agent("be-dev", "claude")], Probe().Without("setsid"), windows: true, CancellationToken.None);

        Assert.Null(report.Isolation);
        Assert.DoesNotContain(Doctor.Format(report), l => l.StartsWith("process isolation", StringComparison.Ordinal));
        Assert.True(report.AllAgentsCanStart);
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

    // ---- the command, with FakeCli on a temporary PATH -----------------------------------------------------------

    const string AgentsJson = """
        {"version":1,"agents":[
          {"name":"be-dev","role":"dev","cli":"claude"},
          {"name":"fe-dev","role":"dev","cli":"copilot"}]}
        """;

    /// <summary>A project with agents.json and an environment whose PATH holds only the fake CLIs.</summary>
    static CliEnvironment Project(TempDirs dirs, FakeCliPath fake, string? version = null, bool agents = true)
    {
        new ProjectConfig { ProjectId = "01PROJECT", Name = "shop", Server = "http://127.0.0.1:5199" }.Save(dirs.Project);
        WriteCurrentTeamMd(dirs.Project);
        if (agents)
            File.WriteAllText(Path.Combine(dirs.Project, ".team", "agents.json"), AgentsJson);
        // The fake CLIs, plus setsid or perl when the machine has them (process isolation).
        var path = fake.Directory;
        var inherited = Environment.GetEnvironmentVariable("PATH");
        if (!OperatingSystem.IsWindows() && (ExecutableLocator.Find("setsid", inherited) ?? ExecutableLocator.Find("perl", inherited)) is { } tool)
        {
            var bin = dirs.NewDir("isolation");
            File.CreateSymbolicLink(Path.Combine(bin, Path.GetFileName(tool)), tool);
            path += Path.PathSeparator + bin;
        }
        var variables = new Dictionary<string, string?> { ["PATH"] = path, ["FAKE_CLI_LOG"] = fake.LogFile };
        if (version is not null)
            variables["FAKE_CLI_VERSION"] = version;
        return Cli.Offline(dirs) with { Variables = variables };
    }

    static List<string> Lines(string output) => output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToList();

    [Fact]
    public async Task Doctor_with_both_clis_reports_them_ok_and_every_agent_can_start()
    {
        using var dirs = new TempDirs();
        using var fake = FakeCliPath.Create();

        var res = await Cli.RunAsync(Project(dirs, fake), ["doctor"]);

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        var lines = Lines(res.Out);
        Assert.Equal($"claude    ok       2.1.341 (minimum 2.1.0)  {fake.ExecutablePath("claude")}", lines[0]);
        Assert.Equal($"copilot   ok       1.0.117 (minimum 1.0.100)  {fake.ExecutablePath("copilot")}", lines[1]);
        Assert.Equal($"codex     ok       0.178.0 (minimum 0.178.0)  {fake.ExecutablePath("codex")}", lines[2]);
        var agentsAt = 3;
        if (!OperatingSystem.IsWindows())
        {
            Assert.Matches("^process isolation: (setsid|perl)$", lines[3]);
            agentsAt = 4;
        }
        Assert.Equal(["be-dev    claude   can start", "fe-dev    copilot  can start"], lines[agentsAt..]);
    }

    [Fact]
    public async Task Doctor_warns_for_each_agent_whose_TEAM_md_is_old_and_still_exits_0()
    {
        using var dirs = new TempDirs();
        using var fake = FakeCliPath.Create();
        var env = Project(dirs, fake); // both agents work in the project's folder, which is not a git repository
        File.WriteAllText(Path.Combine(dirs.Project, "TEAM.md"), "old rules");

        var res = await Cli.RunAsync(env, ["doctor"]);
        var json = await Cli.RunAsync(env, ["doctor", "--json"]);

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        var warnings = Lines(res.Out).Where(l => l.StartsWith("warning:", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.StartsWith("warning: be-dev: ", warnings[0], StringComparison.Ordinal);
        Assert.StartsWith("warning: fe-dev: ", warnings[1], StringComparison.Ordinal);
        Assert.All(warnings, w => Assert.Contains("TEAM.md has no version", w, StringComparison.Ordinal));
        Assert.Equal(0, json.ExitCode);
        Assert.Equal(warnings, JsonSerializer.Deserialize<DoctorReport>(json.Out, TeamJson.Options)!.Agents.Select(a => a.Warning));
        Assert.Equal("old rules", File.ReadAllText(Path.Combine(dirs.Project, "TEAM.md")));
    }

    [Fact]
    public async Task Doctor_warns_for_an_agent_whose_folder_has_no_TEAM_md_and_still_exits_0()
    {
        using var dirs = new TempDirs();
        using var fake = FakeCliPath.Create();
        var env = Project(dirs, fake);
        File.Delete(Path.Combine(dirs.Project, "TEAM.md"));

        var res = await Cli.RunAsync(env, ["doctor"]);

        Assert.True(res.ExitCode == 0, res.Error + res.Out);
        Assert.Contains(Lines(res.Out), l => l.StartsWith("warning: be-dev: no ", StringComparison.Ordinal));
        Assert.Contains(Lines(res.Out), l => l.StartsWith("warning: fe-dev: no ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Doctor_with_copilot_missing_exits_1_naming_the_agent()
    {
        using var dirs = new TempDirs();
        using var fake = FakeCliPath.Create("claude");

        var res = await Cli.RunAsync(Project(dirs, fake), ["doctor"]);

        Assert.Equal(1, res.ExitCode);
        Assert.Contains("copilot   problem  not found on PATH (minimum 1.0.100)", res.Out, StringComparison.Ordinal);
        Assert.Contains("be-dev    claude   can start", res.Out, StringComparison.Ordinal);
        Assert.Contains("fe-dev    copilot  cannot start: copilot: not found on PATH", res.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_reports_a_cli_older_than_the_minimum()
    {
        using var dirs = new TempDirs();
        using var fake = FakeCliPath.Create();

        var res = await Cli.RunAsync(Project(dirs, fake, version: "2.0.1"), ["doctor"]);

        Assert.Equal(1, res.ExitCode);
        Assert.Contains("claude    problem  version 2.0.1 is older than the minimum 2.1.0 (minimum 2.1.0)", res.Out, StringComparison.Ordinal);
        Assert.Contains("be-dev    claude   cannot start: claude: version 2.0.1 is older than the minimum 2.1.0", res.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_json_is_the_report()
    {
        using var dirs = new TempDirs();
        using var fake = FakeCliPath.Create("claude");

        var res = await Cli.RunAsync(Project(dirs, fake), ["doctor", "--json"]);

        Assert.Equal(1, res.ExitCode);
        var report = JsonSerializer.Deserialize<DoctorReport>(res.Out, TeamJson.Options)!;
        Assert.Equal(["claude", "copilot", "codex"], report.Clis.Select(c => c.Cli));
        Assert.True(report.Clis[0].Ok);
        Assert.Equal("not found on PATH", report.Clis[1].Problem);
        Assert.Equal([true, false], report.Agents.Select(a => a.CanStart));
        Assert.False(JsonDocument.Parse(res.Out).RootElement.GetProperty("allAgentsCanStart").GetBoolean());
    }

    [Fact]
    public async Task Doctor_without_agents_json_checks_the_clis_only()
    {
        using var dirs = new TempDirs();
        using var fake = FakeCliPath.Create();

        var res = await Cli.RunAsync(Project(dirs, fake, agents: false), ["doctor"]);

        Assert.Equal(0, res.ExitCode);
        Assert.Equal("No agents: create .team/agents.json (see `team up --help`).", Lines(res.Out)[^1]);
    }
}
