using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Output;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>
/// `team up`, `run-agent`, `stop`, `restart`, `runners` (specs/005 FR-004, FR-005, FR-014, FR-015, FR-018; contracts/cli.md).
/// </summary>
public static class RunnerCommands
{
    public static IEnumerable<Command> Build(CommandFactory f) => [Up(f), RunAgent(f), Stop(f), Restart(f), Runners(f)];

    // ---- up -----------------------------------------------------------------------------------------------------

    private static Command Up(CommandFactory f)
    {
        var names = new Argument<string[]>("name") { Description = "Agents to start (default: all of .team/agents.json)", Arity = ArgumentArity.ZeroOrMore };
        var acceptWider = AcceptWiderOption();
        var approved = ApprovedOption();
        var command = f.Create("up","Start a runner for each agent of .team/agents.json that is not running yet", async (ctx, ct) =>
        {
            RefuseInsideAgentSession(ctx, "up");
            var team = TeamExecutable.Require(ctx.Env);
            var (project, root, agents) = await LoadAsync(ctx, ct);
            var selected = Select(agents, ctx.Parse.GetValue(names) ?? []);
            ctx.RememberProject(ctx.Located!.Value.Config, root);
            await CheckServerAsync(ctx, ct);
            InstallCopilotHook(ctx, agents, team);
            foreach (var agent in selected)
            {
                if (agent.Permissions == PermissionProfile.Trusted)
                {
                    ctx.Printer.Line($"warning: {agent.Name} uses the trusted profile: its CLI acts without asking anyone.");
                }
                if (TeamFile.Warning(agent.Name, agent.Workdir) is { } oldRules)
                {
                    ctx.Printer.Line(oldRules); // T-48: it never stops the start
                }
                var files = Files(ctx, project, agent.Name);
                // One probe decides: a runner that is locked now is left as it is. Checking again inside StartAsync could find
                // the lock released (a runner shutting down) and start an agent that was never confirmed.
                if (files.IsRunnerLocked())
                {
                    ctx.Printer.Line($"{agent.Name}: already running");
                    continue;
                }
                var refused = ConfirmWider(ctx, root, agent, files.ReadState(), ctx.Parse.GetValue(acceptWider), ctx.Parse.GetValue(approved));
                ctx.Printer.Line($"{agent.Name}: {refused ?? await StartAsync(ctx, project, root, agent, team, ct)}");
            }
            return 0;
        });
        command.Add(names);
        command.Add(acceptWider);
        command.Add(approved);
        return command;
    }

    // ---- run-agent ----------------------------------------------------------------------------------------------

    private static Command RunAgent(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Agent of .team/agents.json to run" };
        var specFile = new Option<string>("--spec-file")
        {
            Description = "The agent as `team up`/`restart` confirmed it (its runner folder's spec.json), instead of .team/agents.json",
        };
        var acceptWider = AcceptWiderOption();
        var command = f.Create("run-agent", "Run one agent's runner in the foreground (what `team up` starts); 0 when stopped, 1 when failed",
            async (ctx, ct) =>
            {
                RefuseInsideAgentSession(ctx, "run-agent");
                var team = TeamExecutable.Require(ctx.Env);
                var wanted = ctx.Parse.GetValue(name)!;
                ProjectRef project;
                AgentSpec agent;
                Func<RunnerState?, bool>? admit = null;
                string? refused = null;
                if (ctx.Parse.GetValue(specFile) is { } spec)
                {
                    // Confirmed by up/restart: agents.json may have changed since, so it is not read again.
                    project = await ctx.ResolveProjectAsync(ct);
                    agent = TakeSpec(Files(ctx, project, wanted), spec);
                }
                else
                {
                    // FR-015 rests on environment variables an agent can unset: a direct start checks by itself.
                    var (loaded, loadedRoot, agents) = await LoadAsync(ctx, ct);
                    project = loaded;
                    agent = Select(agents, [wanted]).Single();
                    var (synced, policyRefused) = await SyncPolicyAsync(ctx, project, Files(ctx, project, agent.Name), agent, write: false, ct);
                    agent = synced ?? throw new CliException(ErrorCodes.ValidationError, $"{agent.Name}: {policyRefused}.",
                        new() { ["field"] = "usageLimits" });
                    var accept = ctx.Parse.GetValue(acceptWider);
                    admit = state => (refused = ConfirmWider(ctx, loadedRoot, agent, state, accept)) is null;
                }
                var adapter = Adapters.Find(agent.Cli)!;
                var cliPath = FindCli(ctx, adapter)
                    ?? throw new CliException(ErrorCodes.ValidationError,
                        $"'{adapter.ExecutableName}' is not on PATH. Run `team doctor` to check the CLIs.", new() { ["field"] = "cli" });
                if (ExecutableLocator.BatchLauncherProblem(cliPath) is { } batch)
                {
                    throw new CliException(ErrorCodes.ValidationError, $"{agent.Name}: {batch}.", new() { ["field"] = "cli" });
                }
                var (cliVersion, tooOld) = await CheckVersionAsync(ctx, adapter, cliPath, ct);
                if (tooOld is not null)
                {
                    throw new CliException(ErrorCodes.ValidationError, $"{agent.Name}: {tooOld}.", new() { ["field"] = "cli" });
                }
                // Started by hand too: a Copilot agent that asks needs its hook (PR #14 item 8).
                InstallCopilotHook(ctx, [agent], team);
                var files = RunnerFiles.For(ctx.Env.DataDirectory, project.Id, agent.Name, ctx.Env.Time);
                var loop = new RunnerLoop(new RunnerLoopOptions
                {
                    Files = files,
                    Agent = new RunnerAgent(project.Id, ctx.ServerUrl, agent),
                    Adapter = adapter,
                    Host = ctx.Env.Processes,
                    Connect = c => JoinAsync(ctx, project.Id, agent, c),
                    TeamExecutable = team,
                    CliExecutable = cliPath,
                    CliVersion = cliVersion,
                    Time = ctx.Env.Time,
                    Timings = new RunnerTimings { Poll = ctx.Env.PollInterval, WaitPerCall = ctx.Env.MaxWaitPerCall },
                    Admit = admit,
                });
                ctx.Printer.Line($"{agent.Name}: runner started (log: `team logs {agent.Name} -f`, stop: `team stop {agent.Name}`).");
                return await loop.RunAsync(ct) switch
                {
                    RunnerExit.Stopped => 0,
                    RunnerExit.Failed => 1,
                    RunnerExit.NotAdmitted => throw new CliException(ErrorCodes.ValidationError, $"{agent.Name}: {refused}.",
                        new() { ["field"] = "permissions" }),
                    _ => throw new CliException(ErrorCodes.ValidationError,
                        $"A runner for '{agent.Name}' is already running. Stop it with `team stop {agent.Name}`.", new() { ["field"] = "name" }),
                };
            });
        command.Add(name);
        command.Add(specFile);
        command.Add(acceptWider);
        return command;
    }

    /// <summary>
    /// The spec up/restart wrote for this agent: only its runner folder's spec.json, read once and deleted, named for
    /// this agent, valid for its CLI's adapter.
    /// </summary>
    private static AgentSpec TakeSpec(RunnerFiles files, string path)
    {
        if (!string.Equals(Path.GetFullPath(path), files.SpecPath, StringComparison.Ordinal))
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"--spec-file must be the runner's own spec file ({files.SpecPath}), written by `team up` or `team restart`.",
                new() { ["field"] = "spec-file" });
        }
        AgentSpec? spec;
        try
        {
            spec = files.ReadSpec();
        }
        finally
        {
            if (File.Exists(files.SpecPath))
            {
                files.ClearSpec();
            }
        }
        if (spec is null || spec.Name != files.Agent)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"No spec for '{files.Agent}' in {files.SpecPath}: start it with `team up {files.Agent}`.", new() { ["field"] = "spec-file" });
        }
        var adapter = Adapters.Find(spec.Cli)
            ?? throw new CliException(ErrorCodes.ValidationError, $"Invalid spec file: unknown cli '{spec.Cli}'.", new() { ["field"] = "cli" });
        if (adapter.Validate(spec) is [var (field, message), ..])
        {
            throw new CliException(ErrorCodes.ValidationError, $"Invalid spec file: {field}: {message}.", new() { ["field"] = field });
        }
        return spec;
    }

    /// <summary>The kind a runner joins with: its adapter's CLI (008: codex was joining as claude).</summary>
    public static CliKind KindOf(string cli) => cli switch
    {
        "copilot" => CliKind.Copilot,
        "codex" => CliKind.Codex,
        "claude" => CliKind.Claude,
        _ => CliKind.Other,
    };

    private static async Task<TeamApiClient> JoinAsync(CommandContext ctx, string projectId, AgentSpec agent, CancellationToken ct)
    {
        var token = ctx.Credentials.Get(projectId, agent.Name, ctx.ServerUrl);
        string? invitation = null;
        if (token == null)
        {
            if (ctx.Credentials.Legacy(projectId).Count > 0)
                throw new CliException(ErrorCodes.Unauthorized, CommandContext.UnboundHint);
            if (ctx.Agent != Identity.Human || ctx.Credentials.Get(projectId, Identity.Human, ctx.ServerUrl) is not { } human)
                throw new CliException(ErrorCodes.Unauthorized, "Only the human can enroll a new runner.");
            using var owner = TeamApiClient.Create(ctx.Env, ctx.ServerUrl, human);
            invitation = (await owner.InviteAsync(projectId, new(agent.Name, agent.Role, agent.Team), ct)).Invitation;
        }
        using var api = TeamApiClient.Create(ctx.Env, ctx.ServerUrl, token);
        var res = await api.JoinAsync(projectId, new JoinRequest
        {
            Invitation = invitation,
            Name = agent.Name,
            Role = agent.Role,
            Team = agent.Team,
            CliKind = KindOf(agent.Cli),
        }, ct);
        ctx.Credentials.Save(projectId, res.Agent.Name, res.Token, ctx.ServerUrl);
        return TeamApiClient.Create(ctx.Env, ctx.ServerUrl, res.Token);
    }

    /// <summary>
    /// The CLI's version for `team runners`, and why it cannot run when it is older than the adapter's minimum (PR #14
    /// item 9: its flags may not exist yet). A CLI whose version cannot be read still runs (`team doctor` reports it).
    /// </summary>
    private static async Task<(string? Shown, string? TooOld)> CheckVersionAsync(CommandContext ctx, ICliAdapter adapter, string cliPath,
        CancellationToken ct)
    {
        var output = await new PathProbe(ctx.Env).ReadVersionAsync(cliPath, ct);
        if (output is null)
        {
            return (null, null);
        }
        if (adapter.ParseVersion(output) is not { } version)
        {
            return (AdapterText.OneLine(output), null);
        }
        var minimum = adapter.MinimumVersion;
        return (version.ToString(), version < minimum
            ? $"{adapter.Cli} {version.ToString(3)} is older than the minimum {minimum.ToString(3)} (run `team doctor`)"
            : null);
    }

    // ---- stop / restart -----------------------------------------------------------------------------------------

    private static Command Stop(CommandFactory f)
    {
        var names = new Argument<string[]>("name") { Description = "Agents to stop", Arity = ArgumentArity.ZeroOrMore };
        var all = new Option<bool>("--all") { Description = "Stop every runner of the project" };
        var now = new Option<bool>("--now") { Description = "Interrupt the turn in progress instead of stopping after it" };
        var command = f.Create("stop", "Stop runners: after the current turn, at once when waiting (--now interrupts the turn)", async (ctx, ct) =>
        {
            // An agent must not be able to stop the team (FR-015 extended to stop and restart).
            RefuseInsideAgentSession(ctx, "stop");
            var wanted = ctx.Parse.GetValue(names) ?? [];
            var everyone = ctx.Parse.GetValue(all);
            if (wanted.Length == 0 && !everyone)
            {
                throw new CliException(ErrorCodes.ValidationError, "Name the agents to stop, or use --all.", new() { ["field"] = "name" });
            }
            var project = await ctx.ResolveProjectAsync(ct);
            var targets = everyone ? AllAgentNames(ctx, project) : wanted.Distinct(StringComparer.Ordinal).ToList();
            var interrupt = ctx.Parse.GetValue(now);
            var files = targets.Select(n => Files(ctx, project, n)).ToList();
            var asked = files.Where(fl => fl.IsRunnerLocked()).ToList();
            foreach (var fl in asked)
            {
                fl.RequestStop(new StopRequest(interrupt, ctx.Env.Time.GetUtcNow()));
            }
            await WaitStoppedAsync(ctx, asked, ctx.Env.StopWait, ct);
            foreach (var fl in files)
            {
                var outcome = !asked.Contains(fl) ? "not running"
                    : !fl.IsRunnerLocked() ? "stopped"
                    : interrupt ? "stopping (interrupting the current turn)" : "stops after the current turn";
                ctx.Printer.Line($"{fl.Agent}: {outcome}");
            }
            return 0;
        });
        command.Add(names);
        command.Add(all);
        command.Add(now);
        return command;
    }

    private static Command Restart(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Agent to restart" };
        var fresh = new Option<bool>("--new-session") { Description = "Start fresh after any active turn finishes" };
        var clear = new Option<bool>("--clear-claude-limit") { Description = "Confirm clearing the project's manual Claude hold" };
        var now = new Option<bool>("--now") { Description = "Interrupt the turn in progress instead of waiting for it" };
        var acceptWider = AcceptWiderOption();
        var approved = ApprovedOption();
        var command = f.Create("restart","Stop an agent's runner, then start it again on the same session", async (ctx, ct) =>
        {
            RefuseInsideAgentSession(ctx, "restart");
            var team = TeamExecutable.Require(ctx.Env);
            var (project, root, agents) = await LoadAsync(ctx, ct);
            var agent = Select(agents, [ctx.Parse.GetValue(name)!]).Single() with { NewSession = ctx.Parse.GetValue(fresh) };
            if (agent.NewSession && ctx.Agent != Identity.Human)
                throw new CliException(ErrorCodes.Forbidden, "Only the human starts a fresh session: run it as human.");
            if (agent.NewSession && ctx.Parse.GetValue(now))
                throw new CliException(ErrorCodes.ValidationError, "A fresh session must wait for active work. Omit --now.");
            ctx.RememberProject(ctx.Located!.Value.Config, root);
            await CheckServerAsync(ctx, ct);
            InstallCopilotHook(ctx, agents, team);
            if (ctx.Parse.GetValue(clear))
            {
                if (ctx.AsOption != "human" || !ctx.Env.InputIsTerminal)
                    throw new CliException(ErrorCodes.Forbidden, "Use --as human from an interactive terminal.");
                ctx.Env.Out.Write($"Clear the manual Claude limit for every Claude runner in {project.Name}? [y/N] ");
                ctx.Env.Out.Flush();
                if (ctx.Env.In.ReadLine()?.Trim().ToLowerInvariant() is not ("y" or "yes")) return 1;
                var (client, _) = await ctx.AuthenticatedAsync(ct);
                using (client) await client.ClearClaudeLimitAsync(project.Id, ct);
            }
            // Asked before stopping: a refusal leaves the running runner as it is.
            if (ConfirmWider(ctx, root, agent, Files(ctx, project, agent.Name).ReadState(), ctx.Parse.GetValue(acceptWider),
                    ctx.Parse.GetValue(approved)) is { } refused)
            {
                ctx.Printer.Line($"{agent.Name}: {refused}");
                return 0;
            }
            var files = Files(ctx, project, agent.Name);
            if (files.IsRunnerLocked())
            {
                files.RequestStop(new StopRequest(ctx.Parse.GetValue(now), ctx.Env.Time.GetUtcNow()));
                if (!await WaitStoppedAsync(ctx, [files], ctx.Env.StopWait, ct))
                {
                    ctx.Printer.Line($"{agent.Name}: waiting for the current turn…");
                    await WaitStoppedAsync(ctx, [files], Timeout.InfiniteTimeSpan, ct);
                }
                ctx.Printer.Line($"{agent.Name}: stopped");
            }
            ctx.Printer.Line($"{agent.Name}: {await StartAsync(ctx, project, root, agent, team, ct)}");
            return 0;
        });
        command.Add(fresh);
        command.Add(clear);
        command.Add(name);
        command.Add(now);
        command.Add(acceptWider);
        command.Add(approved);
        return command;
    }

    private static Option<string[]> ApprovedOption() =>
        new("--approved") { Description = "Fingerprint of an agent and its wider permissions as shown and approved (console); repeatable", AllowMultipleArgumentsPerToken = false };

    private static Option<bool> AcceptWiderOption() =>
        new("--accept-wider") { Description = "Start agents whose permissions in agents.json got wider since their last start, without asking" };

    /// <summary>
    /// T-9: lists what got wider since the runner's last start; null when the agent may start (nothing wider, first start,
    /// --accept-wider, or a yes on the terminal), otherwise the outcome line. Without a terminal it never asks.
    /// </summary>
    private static string? ConfirmWider(CommandContext ctx, string projectRoot, AgentSpec agent, RunnerState? state, bool acceptWider,
        string[]? approved = null)
    {
        var changes = WiderPermissions.ForStart(state, projectRoot, agent);
        // An approval given for what was shown (console, add-agent) binds every agent the command starts, also one with
        // nothing wider: a replacement that happens to need no question is still not what was approved.
        if (approved is { Length: > 0 })
        {
            foreach (var change in changes)
            {
                ctx.Printer.Line($"{agent.Name}: {change}");
            }
            return approved.Contains(WiderPermissions.Fingerprint(agent, changes), StringComparer.Ordinal)
                ? null
                : "not started: agents.json changed since the permissions were approved, run it again to see the new ones";
        }
        if (changes.Count == 0)
        {
            return null;
        }
        foreach (var change in changes)
        {
            ctx.Printer.Line($"{agent.Name}: {change}");
        }
        var usageChange = changes.Any(line => line.StartsWith("usage limits:", StringComparison.Ordinal));
        if (acceptWider && !usageChange)
        {
            return null;
        }
        if (!ctx.Env.InputIsTerminal)
        {
            if (usageChange) return "cannot start: usage policy needs human confirmation";
            return "cannot start: wider permissions need confirmation, run with --accept-wider";
        }
        ctx.Env.Out.Write("Start with wider permissions? [y/N] ");
        ctx.Env.Out.Flush();
        var answer = ctx.Env.In.ReadLine()?.Trim();
        return string.Equals(answer, "y", StringComparison.OrdinalIgnoreCase) || string.Equals(answer, "yes", StringComparison.OrdinalIgnoreCase)
            ? null
            : "not started: wider permissions not confirmed";
    }

    /// <summary>True when every runner stopped within <paramref name="limit"/> (infinite: until they do).</summary>
    private static async Task<bool> WaitStoppedAsync(CommandContext ctx, IReadOnlyList<RunnerFiles> runners, TimeSpan limit, CancellationToken ct)
    {
        var start = ctx.Env.Time.GetTimestamp();
        while (runners.Any(r => r.IsRunnerLocked()))
        {
            if (limit != Timeout.InfiniteTimeSpan && ctx.Env.Time.GetElapsedTime(start) >= limit)
            {
                return false;
            }
            await Task.Delay(ctx.Env.PollInterval, ctx.Env.Time, ct);
        }
        return true;
    }

    // ---- runners ------------------------------------------------------------------------------------------------

    private static Command Runners(CommandFactory f) =>
        f.Create("runners", "List the runners of .team/agents.json: state, CLI, session, last turn, turns in the last hour, errors",
            async (ctx, ct) =>
            {
                // HOTFIX-005: every agent's state, errors and permission questions: the human's view.
                ctx.RefuseInsideAgentSession("runners", "it shows every agent; use `team logs <your name>`");
                var (project, _, agents) = await LoadAsync(ctx, ct, validate: false);
                var now = ctx.Env.Time.GetUtcNow();
                var rows = agents.Select(a => Describe(ctx, project, a, now)).ToList();
                var usage = await RunnerUsage.ReadAsync(ctx, project.Id, ct);
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i].Json;
                    row["usageAsOf"] = usage?.AsOf;
                    row["usage"] = JsonSerializer.SerializeToNode(usage?.Agents.GetValueOrDefault(agents[i].Name), TeamJson.Options);
                    row["projectUsage"] = JsonSerializer.SerializeToNode(usage?.Project, TeamJson.Options);
                }
                ctx.Printer.Result(new JsonArray(rows.Select(r => (JsonNode)r.Json).ToArray()), () =>
                {
                    string[] header = ["AGENT", "STATE", "CLI", "SESSION", "LAST TURN", "TURNS/H", "PERMISSION", "ERROR"];
                    if (usage is null)
                    {
                        header[^1] += "  (usage unavailable)";
                    }
                    var cells = rows.Select(r => r.Cells).Prepend(header).ToList();
                    var widths = Enumerable.Range(0, header.Length - 1).Select(i => cells.Max(c => c[i].Length)).ToList();
                    var color = ctx.Env.OutputIsTerminal && string.IsNullOrEmpty(ctx.Env.Variable("NO_COLOR"));
                    foreach (var row in cells)
                    {
                        var padded = row.Take(header.Length - 1).Select((c, i) => c.PadRight(widths[i])).Append(row[^1]).ToArray();
                        if (color && ctx.Env.Out is TerminalWriter terminal && row[1].StartsWith("attached (", StringComparison.Ordinal))
                        {
                            terminal.Write(padded[0] + "  ");
                            terminal.WriteAttention(row[1]);
                            terminal.WriteLine(new string(' ', widths[1] - row[1].Length + 2) + string.Join("  ", padded.Skip(2)).TrimEnd());
                        }
                        else ctx.Printer.Line(string.Join("  ", padded).TrimEnd());
                    }
                    if (usage is not null)
                    {
                        ctx.Printer.Line($"Usage today (UTC) as of {usage.AsOf.UtcDateTime:u}");
                        ctx.Printer.Line("  Project: " + RunnerUsage.Format(usage.Project));
                        foreach (var agent in agents)
                        {
                            ctx.Printer.Line($"  {agent.Name}: {RunnerUsage.Format(usage.Agents.GetValueOrDefault(agent.Name))}");
                        }
                    }
                });
                return 0;
            });

    private static (JsonObject Json, string[] Cells) Describe(CommandContext ctx, ProjectRef project, AgentSpec agent, DateTimeOffset now)
    {
        var view = RunnerStatusReader.Read(Files(ctx, project, agent.Name));
        var state = view.State;

        var json = state is null
            ? new JsonObject { ["agent"] = agent.Name, ["cli"] = agent.Cli }
            : JsonSerializer.SerializeToNode(state, RunnerFiles.JsonOptions)!.AsObject();
        json["state"] = view.StateName;
        if (view.PermissionQuestionId is not null)
        {
            json["permission"] = view.PermissionQuestionId;
        }
        if (view.PermissionPhase is not null)
        {
            json["permissionPhase"] = view.PermissionPhase;
        }
        if (view.Error is not null)
        {
            // T-17 review: an unreadable state.json is this row's error, the other runners are still listed.
            json["error"] = view.Error;
        }

        var turnsPerHour = state?.TurnStarts.Count(s => s > now.AddHours(-1)) ?? 0;
        var lastTurn = state?.LastTurn is { } t
            ? $"{(t.EndedAt ?? t.StartedAt).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)} {(t.Outcome is { } o ? o.ToString().ToLowerInvariant() : "running")}"
              // costUsd is an estimate at API prices, not a charge (subscription logins pay nothing extra).
              + (t.CostUsd is { } cost ? $", est. API cost ${cost.ToString("0.00", CultureInfo.InvariantCulture)}" : "")
            : "-";
        string[] cells =
        [
            agent.Name,
            view.Label,
            state?.CliVersion is { } v ? $"{agent.Cli} {v}" : agent.Cli,
            state is null ? "-" : state.SessionId[..Math.Min(8, state.SessionId.Length)],
            lastTurn,
            turnsPerHour.ToString(CultureInfo.InvariantCulture),
            view.PermissionQuestionId ?? "-",
            (view.Error ?? state?.LastError) is { } e ? AdapterText.OneLine(e) : "-",
        ];
        return (json, cells);
    }

    // ---- shared -------------------------------------------------------------------------------------------------

    /// <summary>FR-015: an agent's CLI must not start runners (no agents starting agents).</summary>
    private static void RefuseInsideAgentSession(CommandContext ctx, string command)
    {
        ctx.RefuseInsideAgentSession(command, "only the human starts runners");
        if (ctx.Agent != Identity.Human && command != "stop")
            throw new CliException(ErrorCodes.Unauthorized, "Only the human can start runners.");
    }

    private static async Task<(ProjectRef Project, string Root, IReadOnlyList<AgentSpec> Agents)> LoadAsync(CommandContext ctx,
        CancellationToken ct, bool validate = true)
    {
        var project = await ctx.ResolveProjectAsync(ct);
        if (ctx.Located is not { } found || found.Config.ProjectId != project.Id)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"Run this command in the folder of project '{project.Name}': .team/agents.json is read from there.", new() { ["field"] = "project" });
        }
        var agents = AgentsFile.Load(found.Root);
        if (validate)
        {
            for (var i = 0; i < agents.Count; i++)
            {
                if (Adapters.Find(agents[i].Cli)?.Validate(agents[i]) is [var (field, message), ..])
                {
                    var at = $"agents[{i.ToString(CultureInfo.InvariantCulture)}].{field}";
                    throw new CliException(ErrorCodes.ValidationError, $"Invalid agents file: {at}: {message}.", new() { ["field"] = at });
                }
            }
        }
        return (project, found.Root, agents);
    }

    private static List<AgentSpec> Select(IReadOnlyList<AgentSpec> agents, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return [.. agents];
        }
        var selected = new List<AgentSpec>();
        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            selected.Add(agents.FirstOrDefault(a => a.Name == name)
                ?? throw new CliException(ErrorCodes.AgentNotFound, $"Agent '{name}' is not in .team/agents.json.", new() { ["agent"] = name }));
        }
        return selected;
    }

    private static List<string> AllAgentNames(CommandContext ctx, ProjectRef project)
    {
        var names = new List<string>();
        if (ctx.Located is { } found && found.Config.ProjectId == project.Id && File.Exists(AgentsFile.PathIn(found.Root)))
        {
            try
            {
                names.AddRange(AgentsFile.Load(found.Root).Select(a => a.Name));
            }
            catch (CliException ex) when (ex.Code == ErrorCodes.ValidationError)
            {
                // An agents.json being edited, or naming a deleted workdir: the runner folders still list the live
                // runners, which must stay stoppable (PR #14 item 10).
            }
        }
        names.AddRange(RunnerFiles.ForProject(ctx.Env.DataDirectory, project.Id).Select(r => r.Agent).Where(n => !names.Contains(n)));
        return names;
    }

    private static RunnerFiles Files(CommandContext ctx, ProjectRef project, string agent)
    {
        try
        {
            return RunnerFiles.For(ctx.Env.DataDirectory, project.Id, agent, ctx.Env.Time);
        }
        catch (ArgumentException ex)
        {
            throw new CliException(ErrorCodes.ValidationError, ex.Message, new() { ["field"] = "name" });
        }
    }

    private static async Task CheckServerAsync(CommandContext ctx, CancellationToken ct)
    {
        using var api = ctx.Anonymous();
        await api.HealthAsync(ct);
    }

    private static string? FindCli(CommandContext ctx, ICliAdapter adapter) =>
        ExecutableLocator.Find(adapter.ExecutableName, ctx.Env.Variable("PATH"), ctx.Env.Variable("PATHEXT"));

    /// <summary>Copilot asks through a global hook file: installed when a Copilot agent uses ask or edits.</summary>
    private static void InstallCopilotHook(CommandContext ctx, IReadOnlyList<AgentSpec> agents, string team)
    {
        if (!agents.Any(a => a.Cli == "copilot" && a.Permissions is PermissionProfile.Ask or PermissionProfile.Edits))
        {
            return;
        }
        var path = CopilotHookFile.PathFor(ctx.Env);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, CopilotHookFile.Content(team));
    }

    /// <summary>Starts `team run-agent` detached unless a runner is alive; the outcome for the line.</summary>
    private static async Task<string> StartAsync(CommandContext ctx, ProjectRef project, string root, AgentSpec agent, string team,
        CancellationToken ct)
    {
        var files = Files(ctx, project, agent.Name);
        files.EnsureDirectory();
        if (files.IsRunnerLocked())
        {
            return "already running";
        }
        var adapter = Adapters.Find(agent.Cli)!;
        if (FindCli(ctx, adapter) is not { } cliPath)
        {
            return $"cannot start: '{adapter.ExecutableName}' is not on PATH (run `team doctor`)";
        }
        if (ExecutableLocator.BatchLauncherProblem(cliPath) is { } batch)
        {
            return $"cannot start: {batch}";
        }
        if ((await CheckVersionAsync(ctx, adapter, cliPath, ct)).TooOld is { } tooOld)
        {
            return $"cannot start: {tooOld}";
        }
        // A stop file left by an earlier stop would stop the new runner at once (runner.md decisions).
        if (File.Exists(files.StopPath))
        {
            files.ClearStop();
        }
        var (synced, refused) = await SyncPolicyAsync(ctx, project, files, agent, write: true, ct);
        if (refused is not null)
        {
            return refused;
        }
        // The agent as confirmed here: the runner must not read an agents.json edited after the check (PR #14).
        files.WriteSpec(synced!);
        ctx.Env.Processes.StartDetached(new CliInvocation(team, ["run-agent", agent.Name, "--spec-file", files.SpecPath], root,
            new Dictionary<string, string>
            {
                [CliEnvironment.ProjectVariable] = project.Id,
                [CliEnvironment.ServerVariable] = ctx.ServerUrl,
            }));
        return "started";
    }

    /// <summary>
    /// The agent bound to the server's approved usage policy revision, or why it cannot run. Only the human writes the
    /// policy (T-31 review 1: the stored human token is not lent to `--as &lt;agent&gt;`), and only when
    /// <paramref name="write"/> (up/restart, after confirmation); a direct run-agent runs on the policy as approved or
    /// not at all (review 2: revision 0 would run uncapped, or fail against a prior grant).
    /// </summary>
    private static async Task<(AgentSpec? Agent, string? Refused)> SyncPolicyAsync(CommandContext ctx, ProjectRef project,
        RunnerFiles files, AgentSpec agent, bool write, CancellationToken ct)
    {
        // T-31 round 2 review 4: identity before credentials. `--as <agent>` never loads the human token, not even to
        // read the policy; such a start carries no usage policy and is refused when agents.json sets one.
        if (ctx.Agent != Identity.Human)
        {
            return agent.UsageLimits != null || agent.RotateAbove != null
                ? (null, "not started: only the human starts agents with usage limits; run it as human")
                : (agent, null);
        }
        if (ctx.Credentials.Get(project.Id, Identity.Human, ctx.ServerUrl) is not { } token)
        {
            return agent.UsageLimits != null || agent.RotateAbove != null
                ? (null, "not started: a human session is required for usage limits")
                : (agent, null);
        }
        using var api = TeamApiClient.Create(ctx.Env, ctx.ServerUrl, token);
        var current = await api.PolicyAsync(project.Id, agent.Name, ct);
        if (current.Limits != agent.UsageLimits || current.RotateAbove != agent.RotateAbove)
        {
            if (!write)
                return (null, "not started: usage limits in agents.json are not the approved ones; start it with `team up` to approve them");
            var old = files.ReadState()?.GrantedPermissions;
            if (old?.UsageLimits != current.Limits || old?.RotateAbove != current.RotateAbove)
                return (null, "not started: stored usage policy changed. Restore the approved settings before editing them.");
            current = await api.SetPolicyAsync(project.Id, agent.Name, current with { Limits = agent.UsageLimits, RotateAbove = agent.RotateAbove }, ct);
        }
        return (agent with { PolicyRevision = current.Revision }, null);
    }
}
