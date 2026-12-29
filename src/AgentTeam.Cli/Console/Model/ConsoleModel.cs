using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console.Model;

/// <summary>A known project's connection state (006 data-model.md `Known project`, derived at runtime).</summary>
public enum ProjectState
{
    Connecting,
    Online,
    Offline,
    FolderNotFound,

    /// <summary>The folder's config now holds another project id: shown, never followed.</summary>
    Mismatch,
}

/// <summary>The panes of a project view (T-41: the board is on the web, the feed is a view of its own).</summary>
public enum ProjectPane
{
    Agents,
}

/// <summary>What the console shows: Overview | Project(pid, pane) | Agent(pid, agent, raw) | Feed(pid).</summary>
public abstract record ConsoleView
{
    private ConsoleView()
    {
    }

    public static ConsoleView Overview { get; } = new OverviewView();

    private sealed record OverviewView : ConsoleView;

    public sealed record Project(string ProjectId, ProjectPane Pane) : ConsoleView;

    public sealed record Agent(string ProjectId, string AgentName, bool Raw) : ConsoleView;

    public sealed record Feed(string ProjectId) : ConsoleView;
}

/// <summary>One runner as the console lists it: the same status `team runners` derives (T-17 RunnerStatusReader).</summary>
public sealed record RunnerView(string ProjectId, string Agent, RunnerStatusView Status)
{
    public DateTimeOffset? Since => Status.State?.Since;

    /// <summary>The CLI agents.json asks for.</summary>
    public string? DeclaredCli { get; init; }

    /// <summary>claude, codex, copilot: what the runner was started with, else what it would start with.</summary>
    public string? Cli => Status.State?.Cli ?? DeclaredCli;

    public LastTurn? LastTurn => Status.State?.LastTurn;

    /// <summary>Messages delivered whose turn has not succeeded yet (state.json pendingMessages).</summary>
    public int Queued => Status.State?.PendingMessages.Count ?? 0;

    /// <summary>The session exists (state.json sessionCreated).</summary>
    public bool HasSession => Status.State?.SessionCreated ?? false;

    public string? Permission => Status.PermissionQuestionId;
}

/// <summary>A runner waiting on a permission question (data-model.md `Pending permission question`).</summary>
public sealed record PendingQuestion(string ProjectId, string Agent, string QuestionId, string Tool, string? Request,
    DateTimeOffset Since, DateTimeOffset ExpiresAt);

/// <summary>What the console last learned about one project; an offline project keeps its last snapshot.</summary>
public sealed record ProjectSnapshot(ProjectState State, BoardViewDto? Board, IReadOnlyList<MessageDto> Feed,
    IReadOnlyList<RunnerView> Runners, string? Error)
{
    public const int FeedLimit = 200;

    public static ProjectSnapshot Initial { get; } = new(ProjectState.Connecting, null, [], [], null);

    /// <summary>Messages seen but trimmed from <see cref="Feed"/> (the feed shows "N more").</summary>
    public int FeedHidden { get; init; }

    /// <summary>010: the newest permission requests, open and closed, oldest first.</summary>
    public IReadOnlyList<PermissionDto> Permissions { get; init; } = [];

    /// <summary>The feed with only its newest <see cref="FeedLimit"/> messages (input in arrival order).</summary>
    public ProjectSnapshot WithFeed(IEnumerable<MessageDto> messages) => this with { Feed = [.. messages.TakeLast(FeedLimit)] };
}

/// <summary>A known project and its snapshot.</summary>
public sealed record ConsoleProject(KnownProject Known, ProjectSnapshot Snapshot);

/// <summary>
/// The console's state (006 data-model.md `Console model`): the only state that survives an attach; views are rebuilt
/// from it. Not thread-safe: touched only on the UI thread.
/// </summary>
public sealed class ConsoleModel
{
    private List<ConsoleProject> projects = [];
    private List<PendingQuestion> questions = [];

    /// <summary>The known projects in projects.json order.</summary>
    public IReadOnlyList<ConsoleProject> Projects => projects;

    /// <summary>Pending permission questions of all projects, oldest first.</summary>
    public IReadOnlyList<PendingQuestion> Questions => questions;

    public ConsoleView View { get; set; } = ConsoleView.Overview;

    public Selection Selection { get; } = new();

    /// <summary>The <see cref="Selection"/> list of a project's agents.</summary>
    public static string AgentList(string projectId) => $"project:{projectId}:agents";

    /// <summary>The live activity shows the recorded JSON lines (`r`).</summary>
    public bool RawActivity { get; set; }

    /// <summary>What `y`/`n` wait for, whichever screen is open.</summary>
    public ConsolePrompts Prompts { get; } = new();

    public PaletteHistory PaletteHistory { get; } = new();

    /// <summary>What the palette's output pane shows: typed commands, their output, and every action's result.</summary>
    public PaletteOutput PaletteOutput { get; } = new();

    /// <summary>True while an add-agent run is in progress: `q` asks before quitting (UI thread only).</summary>
    public bool AddAgentRunning { get; set; }

    public ConsoleProject? Find(string projectId) => projects.Find(p => p.Known.ProjectId == projectId);

    /// <summary>
    /// Replaces the list of known projects: projects already there keep their snapshot (with the new entry), new ones
    /// start <see cref="ProjectState.Connecting"/>, the others go with their questions.
    /// </summary>
    public void SetProjects(IEnumerable<KnownProject> known)
    {
        projects = [.. known.Select(k => new ConsoleProject(k, Find(k.ProjectId)?.Snapshot ?? ProjectSnapshot.Initial))];
        questions = [.. questions.Where(q => Find(q.ProjectId) is not null)];
    }

    /// <summary>Changes a project's snapshot; an unknown project is ignored (it may have been forgotten meanwhile).</summary>
    public void UpdateSnapshot(string projectId, Func<ProjectSnapshot, ProjectSnapshot> change)
    {
        var index = projects.FindIndex(p => p.Known.ProjectId == projectId);
        if (index >= 0)
        {
            projects[index] = projects[index] with { Snapshot = change(projects[index].Snapshot) };
        }
    }

    /// <summary>
    /// Replaces the pending questions (those of unknown projects are dropped), ordered by <c>since</c>; a request text
    /// already fetched for a question id is kept.
    /// </summary>
    public void SetQuestions(IEnumerable<PendingQuestion> pending)
    {
        var requests = questions.Where(q => q.Request is not null).ToDictionary(q => q.QuestionId, q => q.Request);
        questions = [.. pending
            .Where(q => Find(q.ProjectId) is not null)
            .Select(q => q.Request is null && requests.TryGetValue(q.QuestionId, out var request) ? q with { Request = request } : q)
            .OrderBy(q => q.Since)];
    }

    /// <summary>Sets the request text (the question message's body, already escaped) of a pending question.</summary>
    public void SetRequest(string questionId, string request) =>
        questions = [.. questions.Select(q => q.QuestionId == questionId ? q with { Request = request } : q)];

    /// <summary>The requests whose block was sent: no longer listed, unless it fails.</summary>
    public HashSet<string> Blocking { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 010: the leads' approvals the human can still block (of one project, or of all), the one that ends first on top. One
    /// whose time is up stays until the server closes it: the action runs only when the agent asks again. Not in a project
    /// that is offline: nobody here knows how it ended.
    /// </summary>
    public IReadOnlyList<UndoWindow> UndoWindows(DateTimeOffset now, string? projectId = null) =>
    [
        .. projects.Where(p => projectId is null || p.Known.ProjectId == projectId)
            .SelectMany(p => p.Snapshot.Permissions
                .Where(r => r.State == PermissionState.Undo && !Blocking.Contains(r.Id))
                .Select(r => new UndoWindow(p.Known.ProjectId, r))
                .Where(w => p.Snapshot.State == ProjectState.Online || w.EndsAt > now))
            .OrderBy(w => w.EndsAt),
    ];

    /// <summary>Takes one poll of the runner files: each project's rows and all pending questions.</summary>
    public void Apply(RunnerWatcher.WatchResult result)
    {
        foreach (var (projectId, runners) in result.Runners)
        {
            UpdateSnapshot(projectId, s => s with { Runners = runners });
        }
        SetQuestions(result.Questions);
    }
}

/// <summary>
/// The selected item of each list (agents, tasks, questions …), by key, never by index: a list that changes keeps the
/// same item selected, and when that item is gone the nearest one that survived (next first, then previous).
/// </summary>
public sealed class Selection
{
    private readonly Dictionary<string, (List<string> Keys, string? Selected)> lists = new(StringComparer.Ordinal);

    public string? Get(string list) => lists.TryGetValue(list, out var entry) ? entry.Selected : null;

    /// <summary>Selects <paramref name="key"/> if the list (as last reconciled) holds it.</summary>
    public void Set(string list, string key)
    {
        if (lists.TryGetValue(list, out var entry) && entry.Keys.Contains(key, StringComparer.Ordinal))
        {
            lists[list] = entry with { Selected = key };
        }
    }

    /// <summary>Records the list's current keys and returns the selection kept or moved to the nearest item.</summary>
    public string? Reconcile(string list, IReadOnlyList<string> keys)
    {
        var previous = lists.TryGetValue(list, out var entry) ? entry : ([], null);
        var selected = Nearest(previous.Keys, previous.Selected, keys);
        lists[list] = ([.. keys], selected);
        return selected;
    }

    private static string? Nearest(List<string> before, string? selected, IReadOnlyList<string> now)
    {
        if (now.Count == 0)
        {
            return null;
        }
        var present = new HashSet<string>(now, StringComparer.Ordinal);
        if (selected is null || present.Contains(selected))
        {
            return selected ?? now[0];
        }
        var at = before.IndexOf(selected);
        for (var distance = 1; at >= 0 && distance < before.Count; distance++)
        {
            foreach (var i in (int[])[at + distance, at - distance])
            {
                if (i >= 0 && i < before.Count && present.Contains(before[i]))
                {
                    return before[i];
                }
            }
        }
        return now[0];
    }
}

/// <summary>The palette's output pane: the newest <see cref="Limit"/> lines, in memory only.</summary>
public sealed class PaletteOutput
{
    public const int Limit = 500;

    private readonly List<string> lines = [];

    public IReadOnlyList<string> Lines => lines;

    /// <summary>Adds the lines of <paramref name="text"/> (escaped for the terminal).</summary>
    public void Add(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            lines.Add(ConsoleText.SafeOneLine(line));
        }
        if (lines.Count > Limit)
        {
            lines.RemoveRange(0, lines.Count - Limit);
        }
    }
}

/// <summary>The command palette's history: at most <see cref="Limit"/> commands, in memory only (never written to disk).</summary>
public sealed class PaletteHistory
{
    public const int Limit = 100;

    private readonly List<string> items = [];

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<string> Items => items;

    /// <summary>Adds a command (trimmed; blank ignored); one already there moves to the end.</summary>
    public void Add(string command)
    {
        var text = command.Trim();
        if (text.Length == 0)
        {
            return;
        }
        items.Remove(text);
        items.Add(text);
        if (items.Count > Limit)
        {
            items.RemoveRange(0, items.Count - Limit);
        }
    }
}
