using AgentTeam.Cli.Client;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console;

/// <summary>What an action did, for the status line.</summary>
public sealed record ActionResult(bool Ok, string Text);

/// <summary>The console's actions on projects and agents, as human, through the same code as the `team` commands.</summary>
public sealed class ConsoleActions(CliEnvironment env)
{
    private readonly CredentialStore credentials = new(env.DataDirectory);

    /// <summary>The command line every action goes through (the same code as the `team` commands).</summary>
    public Palette Palette { get; } = new(env);

    /// <summary>
    /// Forgets a project: its entry leaves projects.json. Credentials and runner folders stay (FR-016): `team console`
    /// in the folder, `team up` or `team init` list it again.
    /// </summary>
    public ActionResult Forget(KnownProject project)
    {
        try
        {
            new KnownProjects(env.DataDirectory, env.Time).Forget(project.ProjectId);
            return new(true, $"Forgot {project.Name} (its credentials are kept).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CliException)
        {
            return new(false, $"Not forgotten: {ex.Message}");
        }
    }

    /// <summary>The built-in and custom agent profiles.</summary>
    public Profiles.ProfileStore AgentProfiles { get; } = new(env.DataDirectory);

    /// <summary>Adds an agent from a profile (git worktree, agents.json, runner, starting prompt), step by step.</summary>
    public Task<Profiles.AddAgentReport> AddAgentAsync(Profiles.AddAgentRequest request, Action<string> progress, CancellationToken ct) =>
        Task.Run(() => new Profiles.AddAgentRun(new Profiles.AddAgentHost(env, this)).RunAsync(request, progress, ct), CancellationToken.None);

    /// <summary>
    /// Runs a `team` command as human in the project's folder (shortcuts and palette alike); <paramref name="confirm"/>
    /// answers the confirmation question when the command needs one. Off the UI thread.
    /// </summary>
    public Task<PaletteResult> RunAsync(KnownProject project, IReadOnlyList<string> args, Func<string, Task<bool>> confirm,
        CancellationToken ct) =>
        Task.Run(() => Palette.RunAsync(project, args, confirm, ct), CancellationToken.None);

    /// <summary>
    /// y/n on a permission question (FR-005): permission.json is read again right before sending, and a question the
    /// runner no longer waits on is not answered. The answer goes out like `team answer &lt;id&gt; yes|no`.
    /// </summary>
    public async Task<ActionResult> AnswerAsync(KnownProject project, PendingQuestion question, bool yes, CancellationToken ct)
    {
        if (!StillPending(project, question))
        {
            return new(false, $"Question of {question.Agent} ({question.Tool}) is no longer pending.");
        }
        if (credentials.Get(project.ProjectId, Identity.Human, project.Server) is not { } token)
        {
            return new(false, $"Not answered: no human token for project '{project.Name}'.");
        }
        var answer = yes ? "yes" : "no";
        try
        {
            using var api = TeamApiClient.Create(env, project.Server, token);
            await QuestionCommands.SendAnswerAsync(api, project.ProjectId, question.QuestionId, answer, ct);
            return new(true, $"Answered {answer} to {question.Agent} ({question.Tool}).");
        }
        catch (CliException ex)
        {
            return new(false, $"Not answered: {ex.Message}");
        }
    }

    /// <summary>010: `b` on a lead's approval, like `team permission block &lt;id&gt;`. The server says whether it is too late.</summary>
    public async Task<ActionResult> BlockAsync(KnownProject project, UndoWindow window, CancellationToken ct)
    {
        if (credentials.Get(project.ProjectId, Identity.Human, project.Server) is not { } token)
        {
            return new(false, $"Not blocked: no human token for project '{project.Name}'.");
        }
        try
        {
            using var api = TeamApiClient.Create(env, project.Server, token);
            await api.AnswerPermissionAsync(project.ProjectId, window.Permission.Id, PermissionVerdict.Block, null, ct);
            return new(true, $"Blocked {window.Agent} ({window.Permission.Tool}): the action will not run.");
        }
        catch (CliException ex)
        {
            return new(false, $"Not blocked: {ex.Message}");
        }
    }

    private bool StillPending(KnownProject project, PendingQuestion question)
    {
        try
        {
            var permission = RunnerFiles.For(env.DataDirectory, project.ProjectId, question.Agent).TryReadPermission();
            return permission?.QuestionId == question.QuestionId
                && permission.Expired?.Contains(question.QuestionId, StringComparer.Ordinal) != true;
        }
        catch (ArgumentException)
        {
            return false; // not a valid agent folder name
        }
    }
}
