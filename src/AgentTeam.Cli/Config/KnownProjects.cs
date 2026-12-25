using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Config;

/// <summary>One project the human used on this machine (006 data-model.md `Known project`).</summary>
public sealed record KnownProject(string ProjectId, string Name, string Folder, string Server, DateTimeOffset LastSeenAt);

/// <summary>The content of projects.json (contracts/known-projects.md).</summary>
public sealed record KnownProjectsFile(int Version, List<KnownProject> Projects)
{
    public static KnownProjectsFile Empty() => new(1, []);
}

/// <summary>
/// `projects.json` in the data folder (006 T011, contracts/known-projects.md): the projects the console lists. Written
/// by `team init`, `team up`/`restart` and `team console` in a project folder; read by the console, which lists only
/// the projects `credentials.json` holds a human token for. No secrets in it.
/// </summary>
public sealed class KnownProjects(string dataDirectory, TimeProvider? time = null, Action<string>? warn = null)
{
    public const string FileName = "projects.json";

    public const string NothingFoundHint = "Open the console in a project folder or use `team console --add <folder>`.";

    private readonly TimeProvider clock = time ?? TimeProvider.System;

    private readonly AtomicJsonFile<KnownProjectsFile> file =
        new(Path.Combine(dataDirectory, FileName), KnownProjectsFile.Empty) { OnWarning = warn };

    public string FilePath => file.Path;

    public bool Exists => File.Exists(file.Path);

    /// <summary>
    /// Records the project of <paramref name="config"/> found in <paramref name="root"/> (the folder holding `.team/`):
    /// one entry per project id, the latest folder wins, links resolved. The server is the config's, never an
    /// AGENT_TEAM_SERVER override.
    /// </summary>
    public KnownProject Upsert(ProjectConfig config, string root)
    {
        // The console sends the human bearer to this server: a config found in some folder (a clone, a worktree) must not
        // be able to move it. The server already recorded for the project, else the one its runners were started against,
        // wins; a different one is refused (pr-reviewer, 006 finding 1).
        var known = file.Read().Projects.FirstOrDefault(p => p.ProjectId == config.ProjectId)?.Server
            ?? RecordedServers(config.ProjectId).FirstOrDefault();
        if (known is not null && !SameOrigin(known, config.Server))
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"The .team/config.json in {root} names server {config.Server}, but project '{config.Name}' is recorded on this machine with server {known}: " +
                "not recorded. Use the original folder, or run `team init` for a new project.", new() { ["field"] = "server" });
        }
        return Record(config, root, known ?? config.Server);
    }

    private KnownProject Record(ProjectConfig config, string root, string server)
    {
        var entry = new KnownProject(config.ProjectId, config.Name, WiderPermissions.RealPath(root), server, clock.GetUtcNow());
        file.Update(f => f with { Projects = [.. f.Projects.Where(p => p.ProjectId != config.ProjectId), entry] });
        return entry;
    }

    /// <summary>
    /// The human confirmed a new server for the project (`team admin bind-credentials`): the only way a recorded server
    /// changes. <paramref name="located"/> is the project folder already updated to it, if the command ran in one.
    /// </summary>
    public void Rebind(string projectId, string server, (ProjectConfig Config, string Root)? located)
    {
        if (located is { } l)
        {
            Record(l.Config, l.Root, server);
            return;
        }
        file.Update(f => f with { Projects = [.. f.Projects.Select(p => p.ProjectId == projectId ? p with { Server = server } : p)] });
    }

    /// <summary>The servers the runners of the project were started against (agent.json serverUrl).</summary>
    private List<string> RecordedServers(string projectId)
    {
        try
        {
            return RunnerFiles.ForProject(dataDirectory, projectId)
                .Select(r => RunnerServer(r))
                .OfType<string>()
                .ToList();
        }
        catch (ArgumentException)
        {
            return [];
        }
    }

    private static string? RunnerServer(RunnerFiles runner)
    {
        try
        {
            return runner.ReadAgent()?.ServerUrl is { Length: > 0 } url ? url : null;
        }
        catch (RunnerException)
        {
            return null;
        }
    }

    /// <summary>Same scheme, host and port (case and a trailing slash do not matter).</summary>
    private static bool SameOrigin(string a, string b) =>
        Uri.TryCreate(a, UriKind.Absolute, out var x) && Uri.TryCreate(b, UriKind.Absolute, out var y)
        && string.Equals(x.GetLeftPart(UriPartial.Authority), y.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);

    /// <summary>Removes the entry (the console's "forget"); the credentials stay.</summary>
    public void Forget(string projectId) =>
        file.Update(f => f with { Projects = [.. f.Projects.Where(p => p.ProjectId != projectId)] });

    /// <summary>The recorded projects human holds a token for, in the order they were recorded.</summary>
    public IReadOnlyList<KnownProject> List()
    {
        var withHuman = new CredentialStore(dataDirectory).ProjectsWith(Identity.Human);
        return file.Read().Projects.Where(p => withHuman.Contains(p.ProjectId)).ToList();
    }

    /// <summary>
    /// For projects that predate 006: each `runners/&lt;projectId&gt;/&lt;agent&gt;` of a project human has a token for, its
    /// recorded workdir (state.json grantedPermissions), walked up to a `.team/config.json` of that same project. What
    /// is found is recorded (<see cref="Upsert"/>) and returned; unreadable runner files are skipped.
    /// </summary>
    public IReadOnlyList<KnownProject> Discover()
    {
        var withHuman = new CredentialStore(dataDirectory).ProjectsWith(Identity.Human);
        var found = new List<KnownProject>();
        foreach (var projectId in withHuman.Order(StringComparer.Ordinal))
        {
            IReadOnlyList<RunnerFiles> runners;
            try
            {
                runners = RunnerFiles.ForProject(dataDirectory, projectId);
            }
            catch (ArgumentException)
            {
                continue; // not a valid runner folder name
            }
            foreach (var runner in runners)
            {
                if (WorkdirOf(runner) is not { } workdir || !Directory.Exists(workdir))
                {
                    continue;
                }
                (ProjectConfig Config, string Root)? located;
                try
                {
                    located = ProjectConfig.Find(workdir);
                }
                catch (CliException)
                {
                    continue; // an unreadable config on the way up
                }
                // The server is the runner's (agent.json), never the worktree config's: a config that names another
                // server is skipped, so the human bearer cannot be sent there.
                if (located is { } l && l.Config.ProjectId == projectId
                    && RunnerServer(runner) is { } server && SameOrigin(server, l.Config.Server))
                {
                    found.Add(Record(l.Config, l.Root, server));
                    break;
                }
            }
        }
        return found;
    }

    private static string? WorkdirOf(RunnerFiles runner)
    {
        try
        {
            return runner.ReadState()?.GrantedPermissions?.Workdir ?? runner.ReadAgent()?.Agent.Workdir;
        }
        catch (RunnerException)
        {
            return null;
        }
    }
}
