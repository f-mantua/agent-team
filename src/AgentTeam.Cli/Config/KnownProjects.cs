using AgentTeam.Cli.Runner;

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
        var entry = new KnownProject(config.ProjectId, config.Name, WiderPermissions.RealPath(root), config.Server, clock.GetUtcNow());
        file.Update(f => f with { Projects = [.. f.Projects.Where(p => p.ProjectId != config.ProjectId), entry] });
        return entry;
    }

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
                if (located is { } l && l.Config.ProjectId == projectId)
                {
                    found.Add(Upsert(l.Config, l.Root));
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
