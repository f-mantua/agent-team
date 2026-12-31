using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace AgentTeam.Contracts;

/// <summary>Optional body of POST board/access (007): also create an answer token, valid `AnswerHours` (1-168, default 8).</summary>
public sealed record BoardAccessRequest
{
    public bool Write { get; init; }
    public bool Answer { get; init; }
    public int? AnswerHours { get; init; }
}

/// <summary>
/// A new board link (POST board/access): the tokens travel in the url fragment. 007: `AnswerToken` (and when it ends) only
/// when an answer token was asked for; the url then also carries `&amp;answer=&lt;token&gt;`.
/// </summary>
public sealed record BoardAccessDto(string Token, string Url)
{
    public DateTimeOffset? ReadExpiresAt { get; init; }
    public string? SessionId { get; init; }
    public string? WriteToken { get; init; }
    public DateTimeOffset? WriteExpiresAt { get; init; }
    public string? AnswerToken { get; init; }
    public DateTimeOffset? AnswerExpiresAt { get; init; }
}

/// <summary>Why a question is open for the human: a `team permit` question, or an agent's own question.</summary>
public enum OpenQuestionKind { Permission, Question }

/// <summary>A question addressed to the human that nobody has answered yet and that has not expired (007 GET questions/open).</summary>
public sealed record OpenQuestionDto
{
    public required MessageDto Question { get; init; }
    public required OpenQuestionKind Kind { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>GET questions/open: the questions to the human and, apart, those between agents (012; null from an older server).</summary>
public sealed record OpenQuestionsDto(IReadOnlyList<OpenQuestionDto> Questions)
{
    public AgentQuestionsDto? BetweenAgents { get; init; }
}

/// <summary>012: the questions between agents that nobody answered, oldest first, and how many are too old to be listed.</summary>
public sealed record AgentQuestionsDto(IReadOnlyList<AgentQuestionDto> Questions, int OlderHidden);

public sealed record AgentQuestionDto(MessageDto Question, DateTimeOffset? ExpiresAt, IReadOnlyList<QuestionRecipientDto> Recipients);

/// <summary>An agent that was asked. <paramref name="Left"/>: it is not in the team any more.</summary>
public sealed record QuestionRecipientDto(string Address, AgentStatus Status, bool Left);

/// <summary>Everything the board page needs at open, from one store read (data-model.md BoardView).</summary>
public sealed record BoardViewDto
{
    public required ProjectDto Project { get; init; }
    public required DateTimeOffset GeneratedAt { get; init; }
    /// <summary>The event stream resumes from here (null: no events yet).</summary>
    public string? LastEventId { get; init; }
    public IReadOnlyList<BoardTeamDto> Teams { get; init; } = [];
    public IReadOnlyList<BoardTaskDto> Tasks { get; init; } = [];
    /// <summary>All agents except `human`.</summary>
    public IReadOnlyList<BoardAgentDto> Agents { get; init; } = [];
}

public sealed record BoardTeamDto(string Name, string? Lead);

/// <summary>TaskDto plus the dependencies that are not done yet ("T-2", …) and the number of comments.</summary>
public sealed record BoardTaskDto : TaskDto
{
    public BoardTaskDto()
    {
    }

    /// <summary>Copies every field of <paramref name="task"/>.</summary>
    [SetsRequiredMembers]
    public BoardTaskDto(TaskDto task) : base(task)
    {
    }

    public IReadOnlyList<string> OpenDependencies { get; init; } = [];

    /// <summary>How many comments the task has (the card shows it when &gt; 0).</summary>
    public int CommentCount { get; init; }
}

/// <summary>AgentDto plus what the team panel shows (data-model.md BoardAgentDto).</summary>
public sealed record BoardAgentDto : AgentDto
{
    public BoardAgentDto()
    {
    }

    /// <summary>Copies every field of <paramref name="agent"/>.</summary>
    [SetsRequiredMembers]
    public BoardAgentDto(AgentDto agent) : base(agent)
    {
    }

    /// <summary>Numbers of the assigned tasks in doing.</summary>
    public IReadOnlyList<string> CurrentTasks { get; init; } = [];
    public IReadOnlyList<BoardReservationDto> Reservations { get; init; } = [];
    /// <summary>Receipts not acknowledged yet.</summary>
    public int UnackedCount { get; init; }
    public bool NeedsAttention { get; init; }
    public AttentionReason? AttentionReason { get; init; }
}

public sealed record BoardReservationDto(string Id, IReadOnlyList<string> Patterns, DateTimeOffset ExpiresAt);

/// <summary>Why an agent row is highlighted.</summary>
public enum AttentionReason
{
    Offline,
    /// <summary>Has unacknowledged messages and is not waiting for new ones.</summary>
    [JsonStringEnumMemberName("unread_not_waiting")]
    UnreadNotWaiting,
}

/// <summary>Feed filters for GET messages (human only; data-model.md "Feed query"). Newest first.</summary>
public sealed record MessageQuery
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    /// <summary>Sender or recipient.</summary>
    public string? Agent { get; init; }
    public string? Thread { get; init; }
    public MessageType? Type { get; init; }
    /// <summary>Task number or id: messages with a task ref to it or in its thread task-&lt;number&gt;.</summary>
    public string? Task { get; init; }
    /// <summary>Paging: only messages with an id lower than this one.</summary>
    public string? Before { get; init; }
    public int Limit { get; init; } = DefaultLimit;
}
