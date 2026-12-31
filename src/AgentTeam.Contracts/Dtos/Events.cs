using System.Text.Json.Nodes;

namespace AgentTeam.Contracts;

/// <summary>Event kinds (data-model.md Event.kind).</summary>
public static class EventKinds
{
    public const string ProjectInitialized = "project.initialized";
    public const string AgentJoined = "agent.joined";
    public const string AgentLeft = "agent.left";
    public const string MessageSent = "message.sent";
    public const string MessageAcked = "message.acked";
    /// <summary>007: a question to the human was answered or expired. Data: { questionId, state: answered|expired }.</summary>
    public const string QuestionClosed = "question.closed";
    /// <summary>007, transient (SSE only, with include=runner): new runner log lines. Data: { agent, lines }.</summary>
    public const string RunnerLog = "runner.log";
    /// <summary>007, transient: a turn of the runner started or ended. Data: { agent, turn }.</summary>
    public const string RunnerTurn = "runner.turn";
    /// <summary>010: a permission request was created. Data: the <see cref="PermissionDto"/>.</summary>
    public const string PermissionRequested = "permission.requested";
    /// <summary>010: it changed state. Data: the <see cref="PermissionDto"/>.</summary>
    public const string PermissionChanged = "permission.changed";
    /// <summary>010: an answer that was not accepted. Data: { permissionId, by, verdict, code }.</summary>
    public const string PermissionRefused = "permission.refused";
    public const string TaskCreated = "task.created";
    public const string TaskUpdated = "task.updated";
    public const string TaskCommented = "task.commented";
    /// <summary>011: a linked pull request changed state. Data: the <see cref="PullRequestDto"/>.</summary>
    public const string PullRequestUpdated = "pullrequest.updated";
    /// <summary>011: a problem of the checks appeared or ended. Data: { lastProblem }, absent when it ended.</summary>
    public const string PullRequestCheck = "pullrequest.check";
    public const string ContractPublished = "contract.published";
    public const string ReservationCreated = "reservation.created";
    public const string ReservationReleased = "reservation.released";
    public const string ReservationConflict = "reservation.conflict";
}

public sealed record EventDto
{
    public required string Id { get; init; }
    public required DateTimeOffset At { get; init; }
    public required string Actor { get; init; }
    public required string Kind { get; init; }
    public string? SubjectId { get; init; }
    public JsonObject? Data { get; init; }
    /// <summary>Present for message.sent.</summary>
    public MessageDto? Message { get; init; }
}
