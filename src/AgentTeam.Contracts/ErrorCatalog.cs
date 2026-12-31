namespace AgentTeam.Contracts;

/// <summary>Maps code → HTTP status and CLI exit code (contracts/errors.md). Single source of truth.</summary>
public static class ErrorCatalog
{
    private static readonly Dictionary<string, (int Http, int Exit)> Map = new()
    {
        [ErrorCodes.ValidationError] = (400, 2),
        [ErrorCodes.ReservedName] = (400, 2),
        [ErrorCodes.MessageTooLarge] = (413, 2),
        [ErrorCodes.RateLimited] = (429, 1),
        [ErrorCodes.Unauthorized] = (401, 3),
        [ErrorCodes.NotJoined] = (401, 3),
        [ErrorCodes.ForbiddenProject] = (403, 3),
        [ErrorCodes.BroadcastForbidden] = (403, 3),
        [ErrorCodes.DirectiveForbidden] = (403, 3),
        [ErrorCodes.HumanOnly] = (403, 3),
        [ErrorCodes.ForbiddenOrigin] = (403, 3),
        [ErrorCodes.Forbidden] = (403, 3),
        [ErrorCodes.ProjectNotFound] = (404, 4),
        [ErrorCodes.RecipientNotFound] = (404, 4),
        [ErrorCodes.TeamNotFound] = (404, 4),
        [ErrorCodes.AgentNotFound] = (404, 4),
        [ErrorCodes.TaskNotFound] = (404, 4),
        [ErrorCodes.ContractNotFound] = (404, 4),
        [ErrorCodes.MessageNotFound] = (404, 4),
        [ErrorCodes.ReservationNotFound] = (404, 4),
        [ErrorCodes.PermissionNotFound] = (404, 4),
        [ErrorCodes.ProjectNameConflict] = (409, 5),
        [ErrorCodes.AgentNameConflict] = (409, 5),
        [ErrorCodes.TeamNameConflict] = (409, 5),
        [ErrorCodes.TaskAlreadyClaimed] = (409, 5),
        [ErrorCodes.AlreadyAnswered] = (409, 5),
        [ErrorCodes.QuestionExpired] = (409, 5),
        [ErrorCodes.InvalidTransition] = (409, 5),
        [ErrorCodes.VersionConflict] = (409, 5),
        [ErrorCodes.ReservationConflict] = (409, 5),
        [ErrorCodes.TooManyPullRequests] = (409, 5),
        [ErrorCodes.GitHubCheckFailed] = (502, 1),
        [ErrorCodes.WaitTimeout] = (204, 10),
        [ErrorCodes.ServerUnreachable] = (503, 20),
        [ErrorCodes.InternalError] = (500, 1),
    };

    public static int HttpStatus(string code) => Map.TryGetValue(code, out var v) ? v.Http : 500;

    public static int ExitCode(string code) => Map.TryGetValue(code, out var v) ? v.Exit : 1;

    public static IReadOnlyCollection<string> KnownCodes => Map.Keys;
}
