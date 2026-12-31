using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Boards;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Services;

/// <summary>The human's web board (specs/002-web-board): board links, the board view and the message feed. Human only.</summary>
public sealed class WebBoardService(ITeamStore store, TimeProvider time, ITokenService tokens, AgentService agents,
    TaskBoardResolver boards)
{
    /// <summary>How long a board link stays valid (protocol §7); `team board --web` makes a new one.</summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// A new revocable board token for the human (kind board, research.md R2) and the link that carries it in the
    /// fragment: <paramref name="serverUrl"/>/board/{projectId}#token=….
    /// </summary>
    public Task<BoardAccessDto> CreateAccessAsync(Agent caller, string serverUrl, CancellationToken ct = default) =>
        CreateAccessAsync(caller, serverUrl, null, ct);

    /// <summary>
    /// 007: with <see cref="BoardAccessRequest.Answer"/> also an answer token (kind answer) that expires after
    /// <see cref="BoardAccessRequest.AnswerHours"/> (1-168, default 8) and carries `&amp;answer=…` in the link.
    /// </summary>
    public async Task<BoardAccessDto> CreateAccessAsync(Agent caller, string serverUrl, BoardAccessRequest? request, CancellationToken ct = default)
    {
        RequireHuman(caller);
        var hours = request?.AnswerHours ?? DefaultAnswerHours;
        if (request is { Answer: true } && hours is < 1 or > MaxAnswerHours)
        {
            throw TeamException.Validation($"answerHours must be between 1 and {MaxAnswerHours}.", ("field", "answerHours"));
        }
        var now = time.GetUtcNow();
        var token = tokens.NewToken();
        var device = Guid.NewGuid().ToString("N");
        var answer = request is { Answer: true } ? tokens.NewToken() : null;
        var answerExpires = now.AddHours(hours);
        var write = request is { Write: true } ? tokens.NewToken() : null;
        var writeExpires = now.AddHours(8);
        await store.WriteAsync(async s =>
        {
            await s.Agents.RemoveExpiredTokensAsync(now);
            await s.Agents.AddTokenAsync(caller.ProjectId, caller.Name, tokens.Hash(token), now, TokenKind.Board, now + LinkLifetime, device);
            if (write is not null)
                await s.Agents.AddTokenAsync(caller.ProjectId, caller.Name, tokens.Hash(write), now, TokenKind.Write, writeExpires, device);
            if (answer is not null)
            {
                await s.Agents.AddTokenAsync(caller.ProjectId, caller.Name, tokens.Hash(answer), now, TokenKind.Answer, answerExpires, device);
            }
            return 0;
        }, ct);
        var page = Routes.Fill(Routes.BoardPage, ("projectId", caller.ProjectId));
        var fragment = answer is null ? $"token={token}" : $"token={token}&answer={answer}";
        if (write != null) fragment += $"&write={write}";
        return new BoardAccessDto(token, $"{serverUrl.TrimEnd('/')}{page}#{fragment}")
        {
            SessionId = device,
            WriteToken = write,
            WriteExpiresAt = write == null ? null : writeExpires,
            ReadExpiresAt = now + LinkLifetime,
            AnswerToken = answer,
            AnswerExpiresAt = answer is null ? null : answerExpires,
        };
    }

    public const int DefaultAnswerHours = 8;
    public const int MaxAnswerHours = 168;

    /// <summary>Revokes every board and answer token of the project; the human's session tokens stay valid.</summary>
    public async Task RevokeAccessAsync(Agent caller, CancellationToken ct = default)
    {
        RequireHuman(caller);
        await store.WriteAsync(async s =>
        {
            var now = time.GetUtcNow();
            foreach (var kind in new[] { TokenKind.Board, TokenKind.Answer, TokenKind.Write })
                await s.Agents.RevokeTokensAsync(caller.ProjectId, caller.Name, now, kind);
            return 0;
        }, ct);
    }

    /// <summary>
    /// Everything the board page needs at open (data-model.md BoardView), from one store read. Human only.
    /// Reads only: no receipt is marked delivered or acknowledged (FR-027).
    /// </summary>
    public async Task<BoardViewDto> GetViewAsync(Agent caller, CancellationToken ct = default)
    {
        RequireHuman(caller);
        var now = time.GetUtcNow();
        var snapshot = await store.ReadAsync(async s => new Snapshot(
            await s.RequireProjectAsync(caller.ProjectId),
            await s.Events.LastIdAsync(caller.ProjectId),
            await s.Teams.ListAsync(caller.ProjectId),
            await s.Tasks.ListAsync(caller.ProjectId, new TaskFilter()),
            await s.Tasks.ListLastStatusChangesAsync(caller.ProjectId),
            await s.Agents.ListAsync(caller.ProjectId),
            await s.Reservations.ListActiveAsync(caller.ProjectId, now),
            await s.Messages.CountUnackedByAgentAsync(caller.ProjectId),
            await s.Comments.CountByTaskAsync(caller.ProjectId),
            await ProjectPullRequests.LoadAsync(s, caller.ProjectId)), ct);

        var tasksById = snapshot.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        return new BoardViewDto
        {
            Project = snapshot.Project.ToDto(),
            GeneratedAt = now,
            LastEventId = snapshot.LastEventId,
            Teams = [.. snapshot.Teams.Select(t => new BoardTeamDto(t.Name, t.Lead))],
            Tasks = [.. snapshot.Tasks.Select(t => ToBoardTask(t, snapshot.StatusChanges.GetValueOrDefault(t.Id), tasksById,
                snapshot.CommentCounts.GetValueOrDefault(t.Id), snapshot.PullRequests))],
            Agents = [.. snapshot.Agents.Where(a => !a.IsHuman && a.LeftAt is null).Select(a => ToBoardAgent(a, snapshot))],
        };
    }

    /// <summary>
    /// The team panel row (data-model.md BoardAgentDto): an agent needs attention when offline, or when it has
    /// unacknowledged messages and is not waiting for new ones.
    /// </summary>
    private BoardAgentDto ToBoardAgent(Agent agent, Snapshot snapshot)
    {
        var dto = agents.ToDto(agent);
        var unacked = snapshot.Unacked.GetValueOrDefault(agent.Name);
        AttentionReason? reason = dto.Status == AgentStatus.Offline ? AttentionReason.Offline
            : unacked > 0 && dto.Status != AgentStatus.Waiting ? AttentionReason.UnreadNotWaiting
            : null;
        return new BoardAgentDto(dto)
        {
            CurrentTasks = [.. snapshot.Tasks
                .Where(t => t.Assignee == agent.Name && t.Status == TaskState.Doing)
                .Select(t => t.DisplayNumber)],
            Reservations = [.. snapshot.Reservations
                .Where(r => r.Agent == agent.Name)
                .Select(r => new BoardReservationDto(r.Id, r.Patterns, r.ExpiresAt))],
            UnackedCount = unacked,
            NeedsAttention = reason is not null,
            AttentionReason = reason,
        };
    }

    private sealed record Snapshot(
        Project Project,
        string? LastEventId,
        IReadOnlyList<Team> Teams,
        IReadOnlyList<BoardTask> Tasks,
        IReadOnlyDictionary<string, TaskHistoryEntry> StatusChanges,
        IReadOnlyList<Agent> Agents,
        IReadOnlyList<FileReservation> Reservations,
        IReadOnlyDictionary<string, int> Unacked,
        IReadOnlyDictionary<string, int> CommentCounts,
        ProjectPullRequests PullRequests);

    private static BoardTaskDto ToBoardTask(BoardTask task, TaskHistoryEntry? lastStatusChange, Dictionary<string, BoardTask> tasksById,
        int commentCount, ProjectPullRequests pullRequests) =>
        new(pullRequests.AddTo(TaskService.ToDto(task, lastStatusChange)))
        {
            OpenDependencies = [.. task.DependsOn
                .Select(id => tasksById.GetValueOrDefault(id))
                .Where(d => d is not null && d.Status != TaskState.Done)
                .Select(d => d!.DisplayNumber)],
            CommentCount = commentCount,
        };

    /// <summary>The project's message feed, newest first (data-model.md "Feed query"). Human only.</summary>
    /// <remarks>
    /// agent: name (or name@team) as sender or recipient; task: number or id, matching messages with a task ref to it
    /// or in its comment thread. Reads only: no receipt is marked delivered or acknowledged (FR-027).
    /// </remarks>
    public async Task<IReadOnlyList<MessageDto>> QueryMessagesAsync(Agent caller, MessageQuery query, CancellationToken ct = default)
    {
        RequireHuman(caller);
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit is < 1 or > MessageQuery.MaxLimit)
        {
            throw TeamException.Validation($"limit must be between 1 and {MessageQuery.MaxLimit}.", ("field", "limit"));
        }
        var thread = string.IsNullOrWhiteSpace(query.Thread) ? null : query.Thread.Trim();
        if (thread is not null)
        {
            Names.ValidateThread(thread);
        }
        var agent = string.IsNullOrWhiteSpace(query.Agent) ? null : query.Agent.Trim().ToLowerInvariant().Split('@')[0];
        var before = string.IsNullOrWhiteSpace(query.Before) ? null : query.Before.Trim();

        IReadOnlyList<string>? taskRefs = null;
        string? taskThread = null;
        if (!string.IsNullOrWhiteSpace(query.Task))
        {
            var board = await boards.ForProjectAsync(caller.ProjectId, ct);
            var task = await board.GetAsync(caller.ProjectId, query.Task, ct)
                ?? throw TeamException.NotFound(ErrorCodes.TaskNotFound, $"Task '{query.Task}' not found.", ("task", query.Task));
            taskRefs = [task.DisplayNumber, task.Id];
            taskThread = CommentService.ThreadOf(task.DisplayNumber);
        }

        var (messages, byName) = await store.ReadAsync(async s =>
        {
            var all = (await s.Agents.ListAsync(caller.ProjectId)).ToDictionary(a => a.Name);
            var address = agent is not null && all.TryGetValue(agent, out var a) ? a.Address : agent;
            var filter = new MessageFilter(agent, address, thread, query.Type, taskRefs, taskThread, before, query.Limit);
            return (await s.Messages.QueryAsync(caller.ProjectId, filter), all);
        }, ct);
        return [.. messages.Select(m => MessagingService.ToDto(m, byName))];
    }

    /// <summary>
    /// 007: the questions addressed to the human that nobody answered and that have not expired, oldest first. Human
    /// (session or board link). Reads only. `permission` when the thread starts with `perm-` (team permit), else `question`.
    /// 012: apart, the questions between agents.
    /// </summary>
    public async Task<OpenQuestionsDto> OpenQuestionsAsync(Agent caller, CancellationToken ct = default)
    {
        RequireHuman(caller);
        var now = time.GetUtcNow();
        var (questions, (between, older), byName) = await store.ReadAsync(async s =>
            (await s.Questions.OpenToHumanAsync(caller.ProjectId, now),
                await s.Questions.OpenBetweenAgentsAsync(caller.ProjectId, now, now - QuestionService.ListedFor),
                (await s.Agents.ListAsync(caller.ProjectId)).ToDictionary(a => a.Name)), ct);
        return new OpenQuestionsDto([.. questions.Select(q => new OpenQuestionDto
        {
            Question = MessagingService.ToDto(q, byName),
            Kind = q.Thread.StartsWith("perm-", StringComparison.Ordinal) ? OpenQuestionKind.Permission : OpenQuestionKind.Question,
            ExpiresAt = q.ExpiresAt,
        })])
        {
            BetweenAgents = new AgentQuestionsDto([.. between.Select(q => new AgentQuestionDto(MessagingService.ToDto(q, byName), q.ExpiresAt,
                [.. q.Recipients.Where(name => name != AnswerRule.NameOf(q.From)).Select(name => byName[name])
                    .Select(a => new QuestionRecipientDto(a.Address, agents.DeriveStatus(a), a.LeftAt is not null))]))], older),
        };
    }

    internal static void RequireHuman(Agent caller)
    {
        if (!caller.IsHuman)
        {
            throw TeamException.Of(ErrorCodes.HumanOnly,
                "Only the human can use the web board. Run 'team board --web' as the human in the project folder.");
        }
    }
}
