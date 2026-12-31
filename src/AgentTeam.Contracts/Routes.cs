namespace AgentTeam.Contracts;

/// <summary>REST v2 paths (contracts/rest-api.md). Base: <see cref="Base"/>.</summary>
public static class Routes
{
    public const string Base = NetworkRoutes.Base;
    public const string Health = Base + "/health";
    public const string Projects = Base + "/projects";
    public const string Project = Projects + "/{projectId}";
    public const string ProjectBoard = Project + "/board";
    public const string Teams = Project + "/teams";
    public const string TeamLead = Teams + "/{team}/lead";
    public const string Agents = Project + "/agents";
    public const string Join = Agents + "/join";
    public const string Me = Agents + "/me";
    public const string MeStatus = Me + "/status";
    public const string MeLeave = Me + "/leave";
    /// <summary>007: POST by the agent itself (runner upload), GET by the human, the board link or the agent.</summary>
    public const string Usage = Project + "/usage";
    public const string RunnerLog = Agents + "/{name}/runner-log";
    public const string RunnerTurns = Agents + "/{name}/runner-turns";
    public const string Messages = Project + "/messages";
    public const string Message = Messages + "/{messageId}";
    public const string MessageAck = Message + "/ack";
    public const string MessagesAck = Messages + "/ack";
    /// <summary>012: GET, what the human answered in the caller's place and the caller was not told yet.</summary>
    public const string MessageNotices = Messages + "/notices";
    public const string Inbox = Project + "/inbox";
    public const string InboxWait = Inbox + "/wait";
    public const string Thread = Project + "/threads/{thread}";
    public const string Questions = Project + "/questions";
    /// <summary>007: GET, the questions to the human that are still open.</summary>
    public const string QuestionsOpen = Questions + "/open";
    /// <summary>007: POST, answers a question (human session token, answer token or the agent it was addressed to).</summary>
    public const string QuestionAnswer = Questions + "/{questionId}/answer";
    /// <summary>010: permission requests of agents that may be answered by their lead.</summary>
    public const string Permissions = Project + "/permissions";
    public const string Permission = Permissions + "/{permissionId}";
    public const string PermissionAnswer = Permission + "/answer";
    public const string PermissionCancel = Permission + "/cancel";
    public const string Tasks = Project + "/tasks";
    public const string Task = Tasks + "/{taskId}";
    public const string TaskClaim = Task + "/claim";
    public const string TaskAssign = Task + "/assign";
    public const string TaskStatus = Task + "/status";
    /// <summary>2.1: POST, marks tasks in done as Released.</summary>
    public const string TasksRelease = Tasks + "/release";
    public const string TaskComments = Task + "/comments";
    /// <summary>2.1: GET, the pull requests linked to tasks, for any member or board link.</summary>
    public const string PullRequests = Project + "/pull-requests";
    public const string PullRequestLink = PullRequests + "/link";
    public const string PullRequestUnlink = PullRequests + "/unlink";
    public const string PullRequestReports = PullRequests + "/reports";
    public const string Contracts = Project + "/contracts";
    public const string Contract = Contracts + "/{name}";
    public const string ContractVersions = Contract + "/versions";
    public const string ContractSubscribe = Contract + "/subscribe";
    public const string Reservations = Project + "/reservations";
    public const string Reservation = Reservations + "/{reservationId}";
    public const string Events = Project + "/events";
    public const string EventsStream = Events + "/stream";

    // Web board (specs/002-web-board/contracts/rest-api.md). Human only.
    public const string BoardAccess = ProjectBoard + "/access";
    public const string BoardView = ProjectBoard + "/view";
    /// <summary>GET: the project-wide message feed (same path as sending, other method).</summary>
    public const string MessagesFeed = Messages;

    /// <summary>The static page (outside the API base, no data inside).</summary>
    public const string BoardPage = "/board/{projectId}";
    public const string BoardAssets = "/board/assets/{file}";

    /// <summary>Per-project MCP endpoint.</summary>
    public const string Mcp = "/mcp/{projectId}";

    /// <summary>Replaces the {name} parameters of a route template.</summary>
    public static string Fill(string template, params (string Name, string Value)[] values)
    {
        var result = template;
        foreach (var (name, value) in values)
        {
            result = result.Replace("{" + name + "}", Uri.EscapeDataString(value), StringComparison.Ordinal);
        }
        return result;
    }
}

/// <summary>MCP tool names (contracts/mcp-tools.md).</summary>
public static class McpToolNames
{
    public const string RenewSession = "renew_session";
    public const string Join = "join";
    public const string WhoAmI = "whoami";
    public const string ListMembers = "list_members";
    public const string SetStatus = "set_status";
    public const string SendMessage = "send_message";
    public const string ReadInbox = "read_inbox";
    public const string AckMessages = "ack_messages";
    public const string WaitForMessages = "wait_for_messages";
    public const string GetThread = "get_thread";
    public const string Ask = "ask";
    public const string Answer = "answer";
    public const string ListTasks = "list_tasks";
    public const string GetTask = "get_task";
    public const string CreateTask = "create_task";
    public const string ClaimTask = "claim_task";
    public const string AssignTask = "assign_task";
    public const string UpdateTaskStatus = "update_task_status";
    public const string PublishContract = "publish_contract";
    public const string GetContract = "get_contract";
    public const string ListContracts = "list_contracts";
    public const string SubscribeContract = "subscribe_contract";
    public const string ReserveFiles = "reserve_files";
    public const string ReleaseFiles = "release_files";
    public const string ListReservations = "list_reservations";
    // 002: task comments.
    public const string AddComment = "add_comment";
    public const string ListComments = "list_comments";
    public const string GetUsage = "get_usage";
    // 010: permission requests.
    public const string ListPermissions = "list_permissions";
    public const string AnswerPermission = "answer_permission";

    // 2.1: pull requests on tasks.
    public const string LinkPullRequest = "link_pull_request";
    public const string UnlinkPullRequest = "unlink_pull_request";
    public const string ListPullRequests = "list_pull_requests";
    public const string ReleaseTasks = "release_tasks";

    public static IReadOnlyList<string> All { get; } =
    [
        Join, RenewSession, WhoAmI, ListMembers, SetStatus, SendMessage, ReadInbox, AckMessages, WaitForMessages,
        GetThread, Ask, Answer, ListTasks, GetTask, CreateTask, ClaimTask, AssignTask, UpdateTaskStatus,
        PublishContract, GetContract, ListContracts, SubscribeContract, ReserveFiles, ReleaseFiles,
        ListReservations, AddComment, ListComments, GetUsage, ListPermissions, AnswerPermission,
        LinkPullRequest, UnlinkPullRequest, ListPullRequests, ReleaseTasks,
    ];
}
