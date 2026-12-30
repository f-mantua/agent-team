using System.CommandLine;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Commands;

/// <summary>Where `team doctor` looks for executables and how it reads their version (real: ExecutableLocator).</summary>
public interface ICliProbe
{
    /// <summary>Full path of <paramref name="executable"/> on PATH, or null.</summary>
    string? Find(string executable);

    /// <summary>The output of `&lt;path&gt; --version`, or null when it cannot be read.</summary>
    Task<string?> ReadVersionAsync(string path, CancellationToken ct);
}

/// <summary>One supported CLI: where it is, its version against the adapter's minimum, and what is wrong if not ok.</summary>
public sealed record CliCheck(string Cli, string? Path, string? Version, string Minimum, bool Ok, string? Problem);

/// <summary>One agent of agents.json: whether `team up` can start it, and why not.</summary>
public sealed record AgentCheck(string Name, string Cli, bool CanStart, string? Reason)
{
    /// <summary>T-48: the TEAM.md in its folder is missing, unreadable or older than the installed template; it can start all the same.</summary>
    public string? Warning { get; init; }
}

public sealed record DoctorReport(IReadOnlyList<CliCheck> Clis, IReadOnlyList<AgentCheck> Agents)
{
    /// <summary>Unix: how turns get their own process group, `setsid`, `perl` or `missing`; null on Windows.</summary>
    public string? Isolation { get; init; }

    public string? CertificateWarning { get; init; }

    public bool AllAgentsCanStart => Agents.All(a => a.CanStart);
}

/// <summary>The checks of `team doctor` (specs/005 contracts/cli.md, FR-020).</summary>
public static class Doctor
{
    const string PowerShell = "pwsh";

    public static async Task<DoctorReport> CheckAsync(IReadOnlyList<AgentSpec> agents, ICliProbe probe, bool windows, CancellationToken ct)
    {
        var clis = new List<CliCheck>();
        foreach (var adapter in Adapters.All)
        {
            clis.Add(await CheckCliAsync(adapter, probe, ct));
        }
        // The Copilot hook file runs permit through PowerShell on Windows.
        var pwshFound = !windows || probe.Find(PowerShell) is not null;
        // Same order as ProcessHost.FindIsolation: setsid, else perl (macOS), else turns are refused.
        var isolation = windows ? null
            : probe.Find("setsid") is not null ? "setsid"
            : probe.Find("perl") is not null ? "perl"
            : "missing";
        var checks = agents.Select(a => CheckAgent(a, clis, pwshFound, isolation) with { Warning = TeamFile.Warning(a.Name, a.Workdir) }).ToList();
        return new DoctorReport(clis, checks) { Isolation = isolation };
    }

    static async Task<CliCheck> CheckCliAsync(ICliAdapter adapter, ICliProbe probe, CancellationToken ct)
    {
        var minimum = adapter.MinimumVersion.ToString(3);
        if (probe.Find(adapter.ExecutableName) is not { } path)
        {
            return new CliCheck(adapter.Cli, null, null, minimum, false, "not found on PATH");
        }
        if (ExecutableLocator.BatchLauncherProblem(path) is { } batch)
        {
            return new CliCheck(adapter.Cli, path, null, minimum, false, batch);
        }
        var output = await probe.ReadVersionAsync(path, ct);
        if (output is null || adapter.ParseVersion(output) is not { } version)
        {
            return new CliCheck(adapter.Cli, path, null, minimum, false, $"cannot read its version ({adapter.ExecutableName} --version)");
        }
        var shown = version.ToString(3);
        return version < adapter.MinimumVersion
            ? new CliCheck(adapter.Cli, path, shown, minimum, false, $"version {shown} is older than the minimum {minimum}")
            : new CliCheck(adapter.Cli, path, shown, minimum, true, null);
    }

    static AgentCheck CheckAgent(AgentSpec agent, List<CliCheck> clis, bool pwshFound, string? isolation)
    {
        AgentCheck No(string reason) => new(agent.Name, agent.Cli, false, reason);

        if (Adapters.Find(agent.Cli) is not { } adapter)
        {
            return No($"no adapter for cli '{agent.Cli}' (supported: {string.Join(", ", Adapters.All.Select(a => a.Cli))})");
        }
        if (adapter.Validate(agent) is [var (field, message), ..])
        {
            return No($"{field}: {message}");
        }
        var cli = clis.Single(c => c.Cli == adapter.Cli);
        if (!cli.Ok)
        {
            return No($"{cli.Cli}: {cli.Problem}");
        }
        if (!pwshFound && adapter is CopilotAdapter && agent.Permissions is PermissionProfile.Ask or PermissionProfile.Edits)
        {
            return No($"{cli.Cli}: {PowerShell} not found on PATH (the Copilot permission hook runs in PowerShell on Windows)");
        }
        if (isolation == "missing")
        {
            return No("process isolation missing: install setsid (util-linux) or perl");
        }
        return new AgentCheck(agent.Name, agent.Cli, true, null);
    }

    /// <summary>The report as text: one line per CLI, a blank line, one line per agent.</summary>
    public static IReadOnlyList<string> Format(DoctorReport report)
    {
        var lines = new List<string>();
        if (report.CertificateWarning is { } warning) lines.Add($"warning: {warning}");
        foreach (var c in report.Clis)
        {
            var detail = c.Ok
                ? $"{c.Version} (minimum {c.Minimum})  {c.Path}"
                : $"{c.Problem} (minimum {c.Minimum})";
            lines.Add($"{c.Cli,-9} {(c.Ok ? "ok" : "problem"),-8} {detail}");
        }
        if (report.Isolation is { } isolation)
        {
            lines.Add($"process isolation: {isolation}");
        }
        lines.Add("");
        if (report.Agents.Count == 0)
        {
            lines.Add("No agents: create .team/agents.json (see `team up --help`).");
        }
        foreach (var a in report.Agents)
        {
            lines.Add($"{a.Name,-9} {a.Cli,-8} {(a.CanStart ? "can start" : "cannot start: " + a.Reason)}");
        }
        lines.AddRange(report.Agents.Select(a => a.Warning).OfType<string>());
        return lines;
    }
}

/// <summary>The real probe: PATH (and PATHEXT) of the CLI's environment, `--version` run with that environment.</summary>
public sealed class PathProbe(CliEnvironment env) : ICliProbe
{
    static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(15);

    public string? Find(string executable) => ExecutableLocator.Find(executable, env.Variable("PATH"), env.Variable("PATHEXT"));

    public Task<string?> ReadVersionAsync(string path, CancellationToken ct)
    {
        var variables = env.Variables.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!);
        return ExecutableLocator.ReadVersionAsync(path, variables, VersionTimeout, ct);
    }
}

/// <summary>`team doctor [--json]` (specs/005 contracts/cli.md, FR-020): exit 1 when an agent cannot start.</summary>
public static class DoctorCommand
{
    public static Command Build(CommandFactory f) =>
        f.Create("doctor", "Check the agent CLIs (found, version) and whether each agent of .team/agents.json can start", async (ctx, ct) =>
        {
            IReadOnlyList<AgentSpec> agents = ctx.Located is { } found && File.Exists(AgentsFile.PathIn(found.Root))
                ? AgentsFile.Load(found.Root)
                : [];
            var report = await Doctor.CheckAsync(agents, new PathProbe(ctx.Env), OperatingSystem.IsWindows(), ct);
            report = report with { CertificateWarning = CertificateRenewal.CheckPin(ctx) };
            ctx.Printer.Result(report, () =>
            {
                foreach (var line in Doctor.Format(report))
                {
                    ctx.Printer.Line(line);
                }
            });
            return report.AllAgentsCanStart ? 0 : 1;
        });
}
