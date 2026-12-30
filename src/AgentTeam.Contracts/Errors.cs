using System.Text.Json.Nodes;

namespace AgentTeam.Contracts;

/// <summary>Stable error codes, shared by REST, MCP and CLI (contracts/errors.md).</summary>
public static class ErrorCodes
{
    public const string ValidationError = "validation_error";
    public const string MessageTooLarge = "message_too_large";
    public const string ReservedName = "reserved_name";
    public const string RateLimited = "rate_limited";
    public const string Unauthorized = "unauthorized";
    public const string ForbiddenProject = "forbidden_project";
    public const string BroadcastForbidden = "broadcast_forbidden";
    public const string DirectiveForbidden = "directive_forbidden";
    public const string HumanOnly = "human_only";
    public const string ForbiddenOrigin = "forbidden_origin";
    /// <summary>007: the caller may not do this to that agent (e.g. upload another agent's runner log).</summary>
    public const string Forbidden = "forbidden";
    public const string NotJoined = "not_joined";
    public const string ProjectNotFound = "project_not_found";
    public const string RecipientNotFound = "recipient_not_found";
    public const string TeamNotFound = "team_not_found";
    public const string AgentNotFound = "agent_not_found";
    public const string TaskNotFound = "task_not_found";
    public const string ContractNotFound = "contract_not_found";
    public const string MessageNotFound = "message_not_found";
    public const string ReservationNotFound = "reservation_not_found";
    /// <summary>010: no such permission request, or the caller may not see it.</summary>
    public const string PermissionNotFound = "permission_not_found";
    public const string ProjectNameConflict = "project_name_conflict";
    public const string AgentNameConflict = "agent_name_conflict";
    public const string TeamNameConflict = "team_name_conflict";
    public const string TaskAlreadyClaimed = "task_already_claimed";
    /// <summary>007: a question to the human was already answered by the human (details: answeredBy, answeredAt).</summary>
    public const string AlreadyAnswered = "already_answered";
    /// <summary>007: the question's expiresAt passed or an expiry notice replied to it.</summary>
    public const string QuestionExpired = "question_expired";
    public const string InvalidTransition = "invalid_transition";
    public const string VersionConflict = "version_conflict";
    public const string ReservationConflict = "reservation_conflict";
    /// <summary>2.1: a task may have at most 20 pull requests (details: task).</summary>
    public const string TooManyPullRequests = "too_many_pull_requests";
    /// <summary>2.1, from `team pr check` only: GitHub could not be read (details: problem).</summary>
    public const string GitHubCheckFailed = "github_check_failed";
    public const string WaitTimeout = "wait_timeout";
    public const string ServerUnreachable = "server_unreachable";
    public const string InternalError = "internal_error";
}

/// <summary>Single error body: { code, message, details }.</summary>
public sealed record TeamErrorDto
{
    public required string Code { get; init; }
    public required string Message { get; init; }
    public JsonObject? Details { get; init; }
}
