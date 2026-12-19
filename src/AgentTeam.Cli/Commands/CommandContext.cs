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

    /// <summary>Project from --project or AGENT_TEAM_PROJECT (id or name, resolved with GET /projects) or from `.team/config.json`.</summary>
    public async Task<ProjectRef> ResolveProjectAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(ProjectOption))
        {
            using var api = Anonymous();
            var wanted = ProjectOption.Trim();
            var projects = await api.ListProjectsAsync(ct);
            var match = projects.FirstOrDefault(p => p.Id == wanted)
                ?? projects.FirstOrDefault(p => string.Equals(p.Name, wanted, StringComparison.OrdinalIgnoreCase));
            return match is null
                ? throw new CliException(ErrorCodes.ProjectNotFound,
                    $"Project '{wanted}' not found on {api.ServerUrl}. List projects with `team projects`.")
                : new ProjectRef(match.Id, match.Name);
        }
        if (Located is { } found)
        {
            return new ProjectRef(found.Config.ProjectId, found.Config.Name);
        }
        throw new CliException(ErrorCodes.ProjectNotFound,
            $"No project found: .team/config.json is missing in {Env.CurrentDirectory} and its parent folders. " +
            "Run `team init` in the project folder or use --project <id|name>.");
    }

    /// <summary>Client authenticated with the current agent's (--as) token for the project.</summary>
    public async Task<(TeamApiClient Api, ProjectRef Project)> AuthenticatedAsync(CancellationToken ct, bool streaming = false)
    {
        var project = await ResolveProjectAsync(ct);
        var token = Credentials.Get(project.Id, Agent)
            ?? await ResumeExistingAgentAsync(project, ct)
            ?? throw new CliException(ErrorCodes.Unauthorized,
                $"No token for agent '{Agent}' in project '{project.Name}'. " +
                $"Run `team join {Agent} --role <role>` or use --as <agent>.");
        return (TeamApiClient.Create(Env, ServerUrl, token, streaming), project);
    }

    /// <summary>
    /// The agent is already in the project (e.g. joined through the MCP `join` tool) but the CLI has no token for it:
    /// it reads role and team with human's token and resumes (re-join with the same data, which
    /// opens one more session without touching the inbox or the other sessions). Null if not possible.
    /// </summary>
    private async Task<string?> ResumeExistingAgentAsync(ProjectRef project, CancellationToken ct)
    {
        // HOTFIX-005: never human's token inside an agent session (it would re-join any agent for the session).
        if (Agent == Identity.Human || Identity.InAgentSession(Env) || Credentials.Get(project.Id, Identity.Human) is not { } humanToken)
        {
            return null;
        }
        using var api = TeamApiClient.Create(Env, ServerUrl, humanToken);
        var agent = (await api.ListAgentsAsync(project.Id, null, ct)).FirstOrDefault(a => a.Name == Agent);
        if (agent is null)
        {
            return null;
        }
        var res = await api.JoinAsync(project.Id,
            new JoinRequest { Name = agent.Name, Role = agent.Role, Team = agent.Team, CliKind = agent.CliKind }, ct);
        Credentials.Save(project.Id, res.Agent.Name, res.Token);
        return res.Token;
    }
}
