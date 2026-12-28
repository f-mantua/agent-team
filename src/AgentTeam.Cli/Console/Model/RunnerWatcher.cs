using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console.Model;

/// <summary>
/// 006 T021: reads every known project's runner files (the same <see cref="RunnerStatusReader"/> `team runners` uses)
/// into <see cref="RunnerView"/> rows and <see cref="PendingQuestion"/>s, at once and then every
/// <see cref="Interval"/>. Reads only; never throws for a bad file (the row shows the error).
/// </summary>
public sealed class RunnerWatcher(string dataDirectory, TimeProvider? time = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    /// <summary>AgentSpec's default permissionTimeoutMinutes, for an agent found in neither spec.json nor agents.json.</summary>
    private static readonly int DefaultTimeoutMinutes = new AgentSpec { Name = "-", Role = "-", Cli = "-", Workdir = "-" }.PermissionTimeoutMinutes;

    private readonly TimeProvider clock = time ?? TimeProvider.System;

    /// <summary>One poll: rows per project id, and the pending questions of all projects, oldest first.</summary>
    public sealed record WatchResult(IReadOnlyDictionary<string, IReadOnlyList<RunnerView>> Runners, IReadOnlyList<PendingQuestion> Questions);

    public WatchResult Poll(IEnumerable<KnownProject> projects)
    {
        var runners = new Dictionary<string, IReadOnlyList<RunnerView>>(StringComparer.Ordinal);
        var questions = new List<PendingQuestion>();
        foreach (var project in projects)
        {
            runners[project.ProjectId] = PollProject(project, questions);
        }
        return new WatchResult(runners, [.. questions.OrderBy(q => q.Since)]);
    }

    /// <summary>Polls at once, then every <see cref="Interval"/> of the clock, until <paramref name="ct"/>.</summary>
    public async Task RunAsync(Func<IReadOnlyList<KnownProject>> projects, Action<WatchResult> publish, CancellationToken ct)
    {
        // Created before the first poll: a tick that falls due while polling is not lost.
        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            do
            {
                publish(Poll(projects()));
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    private List<RunnerView> PollProject(KnownProject project, List<PendingQuestion> questions)
    {
        IReadOnlyList<AgentSpec> agents;
        try
        {
            agents = AgentsFile.Load(project.Folder);
        }
        catch (Exception ex) when (ex is CliException or IOException or UnauthorizedAccessException)
        {
            agents = []; // the runner folders are still listed
        }
        IReadOnlyList<RunnerFiles> folders;
        try
        {
            folders = RunnerFiles.ForProject(dataDirectory, project.ProjectId);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            folders = [];
        }
        var byAgent = folders.ToDictionary(f => f.Agent, StringComparer.Ordinal);
        var names = agents.Select(a => a.Name)
            .Concat(byAgent.Keys.Except(agents.Select(a => a.Name), StringComparer.Ordinal).Order(StringComparer.Ordinal));
        var rows = new List<RunnerView>();
        foreach (var name in names)
        {
            var files = byAgent.TryGetValue(name, out var found) ? found : RunnerFiles.For(dataDirectory, project.ProjectId, name);
            var status = RunnerStatusReader.Read(files);
            rows.Add(new RunnerView(project.ProjectId, name, status) { DeclaredCli = agents.FirstOrDefault(a => a.Name == name)?.Cli });
            if (status.PermissionQuestionId is { } questionId && Question(project, name, files, questionId, agents) is { } question)
            {
                questions.Add(question);
            }
        }
        return rows;
    }

    private static PendingQuestion? Question(KnownProject project, string agent, RunnerFiles files, string questionId,
        IReadOnlyList<AgentSpec> agents)
    {
        var permission = files.TryReadPermission();
        if (permission is not { Since: { } since } || permission.QuestionId != questionId
            || permission.Expired?.Contains(questionId, StringComparer.Ordinal) == true)
        {
            return null;
        }
        var minutes = TimeoutMinutes(files) ?? agents.FirstOrDefault(a => a.Name == agent)?.PermissionTimeoutMinutes
            ?? DefaultTimeoutMinutes;
        return new PendingQuestion(project.ProjectId, agent, questionId, permission.Tool ?? "?", null, since,
            since.AddMinutes(minutes));
    }

    /// <summary>The timeout the runner actually runs with (its spec.json), when readable.</summary>
    private static int? TimeoutMinutes(RunnerFiles files)
    {
        try
        {
            return files.ReadSpec()?.PermissionTimeoutMinutes;
        }
        catch (RunnerException)
        {
            return null;
        }
    }
}
