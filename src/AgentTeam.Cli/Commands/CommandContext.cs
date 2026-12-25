using System.CommandLine;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;
using AgentTeam.Server;

namespace AgentTeam.Cli.Commands;

/// <summary>Global options, valid for every command (contracts/cli.md).</summary>
public sealed class GlobalOptions
{
    public Option<string?> As { get; } = new("--as") { Description = "Agent running the command (default: TEAM_AGENT or human)", Recursive = true };
    public Option<string?> Project { get; } = new("--project") { Description = "Project (id or name); default: AGENT_TEAM_PROJECT, then .team/config.json", Recursive = true };
    public Option<bool> Json { get; } = new("--json") { Description = "JSON output for agents and scripts", Recursive = true };
    public Option<string?> Server { get; } = new("--server") { Description = "Server URL (default: AGENT_TEAM_SERVER, then .team/config.json)", Recursive = true };

    public void AddTo(Command root)
    {
        root.Add(As);
        root.Add(Project);
        root.Add(Json);
        root.Add(Server);
    }
}

/// <summary>The project a command operates on.</summary>
public sealed record ProjectRef(string Id, string Name);

/// <summary>State of one run: environment, global options, project and server client.</summary>
public sealed class CommandContext
{
    private readonly Lazy<(ProjectConfig Config, string Root)?> located;

    public CommandContext(ParseResult parse, CliEnvironment env, GlobalOptions globals)
    {
        Parse = parse;
        Env = env;
        Printer = new Printer(env, parse.GetValue(globals.Json));
        AsOption = parse.GetValue(globals.As);
        Agent = Identity.Resolve(AsOption, env);
        ProjectOption = NonBlank(parse.GetValue(globals.Project)) ?? NonBlank(env.Variable(CliEnvironment.ProjectVariable));
        ExplicitServer = NonBlank(parse.GetValue(globals.Server));
        ServerOption = NonBlank(parse.GetValue(globals.Server)) ?? NonBlank(env.Variable(CliEnvironment.ServerVariable));
        Credentials = new CredentialStore(env.DataDirectory);
        located = new(() => ProjectConfig.Find(env.CurrentDirectory));
    }

    public ParseResult Parse { get; }
    public CliEnvironment Env { get; }
    public Printer Printer { get; }
    public string Agent { get; }

    /// <summary>The --as value as given, if any.</summary>
    public string? AsOption { get; }

    /// <summary>
    /// Refuses <paramref name="command"/> inside an agent session (TEAM_AGENT or AGENT_TEAM_RUNNER set): FR-015 for the
    /// runner commands, HOTFIX-005 for the other human-only ones. <paramref name="why"/> ends the message.
    /// </summary>
    public void RefuseInsideAgentSession(string command, string why)
    {
        if (Identity.SessionVariable(Env) is { } variable)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"`team {command}` is refused inside an agent session ({variable} is set): {why}.", new() { ["field"] = variable });
        }
    }

    /// <summary>HOTFIX-005: refuses a --as other than TEAM_AGENT inside an agent session (before any command runs).</summary>
    public void RequireOwnIdentity()
    {
        if (Identity.AgentSessionRefusal(AsOption, Env) is { } refusal)
        {
            throw new CliException(ErrorCodes.ValidationError, refusal + ".", new() { ["field"] = "as" });
        }
    }
    /// <summary>--project, otherwise AGENT_TEAM_PROJECT (set by the runner: a worktree beside the repository has no config).</summary>
    public string? ProjectOption { get; }

    /// <summary>--server, otherwise AGENT_TEAM_SERVER.</summary>
    public string? ExplicitServer { get; }
    public string? ServerOption { get; }
    public CredentialStore Credentials { get; }

    /// <summary>`.team/config.json` found by walking up from the current folder, if any.</summary>
    public (ProjectConfig Config, string Root)? Located => located.Value;

    /// <summary>--server, otherwise AGENT_TEAM_SERVER, otherwise the server given in `.team/config.json`, otherwise 127.0.0.1:5199.</summary>
    public string ServerUrl => ServerOption ?? Located?.Config.Server ?? $"http://127.0.0.1:{ServerOptions.DefaultPort}";

    /// <summary>
    /// 006 T013: records the project in projects.json for `team console`. A failing write is a warning line on stderr
    /// (stdout stays clean for --json), never a failed command.
    /// </summary>
    public void RememberProject(ProjectConfig config, string root)
    {
        var known = new KnownProjects(Env.DataDirectory, Env.Time, Warn);
        try
        {
            known.Upsert(config, root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CliException or System.Text.Json.JsonException)
        {
            Warn($"could not record the project in {known.FilePath}: {ex.Message}");
        }
    }

    private void Warn(string text) => Env.Error.WriteLine($"warning: {text}");

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    public TeamApiClient Anonymous() => TeamApiClient.Create(Env, ServerUrl);

    public Task<ProjectRef> ResolveProjectAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ProjectOption is { } option)
        {
            var wanted = option.Trim();
            if (Credentials.Trusted(wanted, ServerUrl))
                return Task.FromResult(new ProjectRef(wanted, wanted));
            var matches = new KnownProjects(Env.DataDirectory).List()
                .Where(p => p.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase) &&
                    Credentials.Trusted(p.ProjectId, ServerUrl)).ToArray();
            if (matches.Length == 1) return Task.FromResult(new ProjectRef(matches[0].ProjectId, matches[0].Name));
            if (Credentials.Legacy(wanted).Count > 0) throw new CliException(ErrorCodes.Unauthorized, UnboundHint);
            throw new CliException(ErrorCodes.ProjectNotFound, "Unknown or ambiguous local project. Use its trusted project ID.");
        }
        if (Located is { } found)
        {
            return Task.FromResult(new ProjectRef(found.Config.ProjectId, found.Config.Name));
        }
        throw new CliException(ErrorCodes.ProjectNotFound,
            $"No project found: .team/config.json is missing in {Env.CurrentDirectory} and its parent folders. " +
            "Run `team init` in the project folder or use --project <id|name>.");
    }

    /// <summary>Client authenticated with the current agent's (--as) token for the project.</summary>
    public async Task<(TeamApiClient Api, ProjectRef Project)> AuthenticatedAsync(CancellationToken ct, bool streaming = false)
    {
        var project = await ResolveProjectAsync(ct);
        var token = Credentials.Get(project.Id, Agent, ServerUrl)
            ?? throw new CliException(ErrorCodes.Unauthorized, Credentials.Legacy(project.Id).ContainsKey(Agent) ? UnboundHint :
                $"No token for agent '{Agent}' in project '{project.Name}'. " +
                $"Run `team join {Agent} --role <role>` or use --as <agent>.");
        return (TeamApiClient.Create(Env, ServerUrl, token, streaming), project);
    }

    /// <summary>What to do with credentials.json entries from before protocol v2; it never suggests which server.</summary>
    public const string UnboundHint =
        "The saved credentials predate protocol v2 and are not bound to a server. The human must confirm it, outside agent sessions, " +
        "in the project folder: `team admin bind-credentials --server <origin>`.";

    public TeamApiClient Administrator()
    {
        RefuseInsideAgentSession("admin", "only the owner manages projects");
        if (Agent == Identity.Human && ComposeOwner.Read(Env.DataDirectory, new Uri(ServerUrl)) is { } imported)
            return TeamApiClient.Create(Env, ServerUrl, imported.Secret, pinnedPem: imported.Certificate);
        var origin = Path.Combine(Env.DataDirectory, "admin.origin");
        var secret = Path.Combine(Env.DataDirectory, "admin.token");
        if (Agent != Identity.Human || !File.Exists(origin) || !File.Exists(secret) ||
            CredentialStore.Origin(File.ReadAllText(origin).Trim()) != CredentialStore.Origin(ServerUrl))
            throw new CliException(ErrorCodes.Unauthorized, "Admin access requires the owner file for this server origin.");
        return TeamApiClient.Create(Env, ServerUrl, File.ReadAllText(secret).Trim());
    }
}
