using System.CommandLine;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;
using AgentTeam.Server;

namespace AgentTeam.Cli.Commands;

/// <summary>Opzioni globali, valide per ogni comando (contracts/cli.md).</summary>
public sealed class GlobalOptions
{
    public Option<string?> As { get; } = new("--as") { Description = "Agente che esegue il comando (default: TEAM_AGENT o human)", Recursive = true };
    public Option<string?> Project { get; } = new("--project") { Description = "Progetto (id o nome); default: .team/config.json", Recursive = true };
    public Option<bool> Json { get; } = new("--json") { Description = "Output JSON per agenti e script", Recursive = true };
    public Option<string?> Server { get; } = new("--server") { Description = "URL del server (default: da .team/config.json)", Recursive = true };

    public void AddTo(Command root)
    {
        root.Add(As);
        root.Add(Project);
        root.Add(Json);
        root.Add(Server);
    }
}

/// <summary>Il progetto su cui opera un comando.</summary>
public sealed record ProjectRef(string Id, string Name);

/// <summary>Stato di un'esecuzione: ambiente, opzioni globali, progetto e client del server.</summary>
public sealed class CommandContext
{
    private readonly Lazy<(ProjectConfig Config, string Root)?> located;

    public CommandContext(ParseResult parse, CliEnvironment env, GlobalOptions globals)
    {
        Parse = parse;
        Env = env;
        Printer = new Printer(env, parse.GetValue(globals.Json));
        Agent = Identity.Resolve(parse.GetValue(globals.As), env);
        ProjectOption = parse.GetValue(globals.Project);
        ServerOption = parse.GetValue(globals.Server);
        Credentials = new CredentialStore(env.DataDirectory);
        located = new(() => ProjectConfig.Find(env.CurrentDirectory));
    }

    public ParseResult Parse { get; }
    public CliEnvironment Env { get; }
    public Printer Printer { get; }
    public string Agent { get; }
    public string? ProjectOption { get; }
    public string? ServerOption { get; }
    public CredentialStore Credentials { get; }

    /// <summary>`.team/config.json` trovato risalendo dalla cartella corrente, se c'è.</summary>
    public (ProjectConfig Config, string Root)? Located => located.Value;

    /// <summary>--server, altrimenti il server indicato in `.team/config.json`, altrimenti 127.0.0.1:5199.</summary>
    public string ServerUrl => ServerOption ?? Located?.Config.Server ?? $"http://127.0.0.1:{ServerOptions.DefaultPort}";

    public TeamApiClient Anonymous() => TeamApiClient.Create(Env, ServerUrl);

    /// <summary>Progetto da --project (id o nome, risolto con GET /projects) o da `.team/config.json`.</summary>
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
                    $"Progetto '{wanted}' non trovato su {api.ServerUrl}. Elenca i progetti con `team projects`.")
                : new ProjectRef(match.Id, match.Name);
        }
        if (Located is { } found)
        {
            return new ProjectRef(found.Config.ProjectId, found.Config.Name);
        }
        throw new CliException(ErrorCodes.ProjectNotFound,
            $"Nessun progetto trovato: manca .team/config.json in {Env.CurrentDirectory} e nelle cartelle superiori. " +
            "Esegui `team init` nella cartella del progetto oppure usa --project <id|nome>.");
    }

    /// <summary>Client autenticato con il token dell'agente corrente (--as) per il progetto.</summary>
    public async Task<(TeamApiClient Api, ProjectRef Project)> AuthenticatedAsync(CancellationToken ct, bool streaming = false)
    {
        var project = await ResolveProjectAsync(ct);
        var token = Credentials.Get(project.Id, Agent)
            ?? await ResumeExistingAgentAsync(project, ct)
            ?? throw new CliException(ErrorCodes.Unauthorized,
                $"Nessun token per l'agente '{Agent}' nel progetto '{project.Name}'. " +
                $"Esegui `team join {Agent} --role <ruolo>` oppure usa --as <agente>.");
        return (TeamApiClient.Create(Env, ServerUrl, token, streaming), project);
    }

    /// <summary>
    /// L'agente è già nel progetto (es. entrato con il tool MCP `join`) ma la CLI non ha il suo token:
    /// legge ruolo e team con il token di human e fa la ripresa (re-join con gli stessi dati, che
    /// apre una sessione in più senza toccare l'inbox né le altre sessioni). Null se non è possibile.
    /// </summary>
    private async Task<string?> ResumeExistingAgentAsync(ProjectRef project, CancellationToken ct)
    {
        if (Agent == Identity.Human || Credentials.Get(project.Id, Identity.Human) is not { } humanToken)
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
