namespace AgentTeam.Contracts;

/// <summary>Path REST v1 (contracts/rest-api.md). Base: <see cref="Base"/>.</summary>
public static class Routes
{
    public const string Base = "/api/v1";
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
    public const string Messages = Project + "/messages";
    public const string Message = Messages + "/{messageId}";
    public const string MessageAck = Message + "/ack";
    public const string MessagesAck = Messages + "/ack";
    public const string Inbox = Project + "/inbox";
    public const string InboxWait = Inbox + "/wait";
    public const string Thread = Project + "/threads/{thread}";
    public const string Questions = Project + "/questions";
    public const string Tasks = Project + "/tasks";
    public const string Task = Tasks + "/{taskId}";
    public const string TaskClaim = Task + "/claim";
    public const string TaskAssign = Task + "/assign";
    public const string TaskStatus = Task + "/status";
    public const string Contracts = Project + "/contracts";
    public const string Contract = Contracts + "/{name}";
    public const string ContractVersions = Contract + "/versions";
    public const string ContractSubscribe = Contract + "/subscribe";
    public const string Reservations = Project + "/reservations";
    public const string Reservation = Reservations + "/{reservationId}";
    public const string Events = Project + "/events";
    public const string EventsStream = Events + "/stream";

    /// <summary>Endpoint MCP per progetto.</summary>
    public const string Mcp = "/mcp/{projectId}";

    /// <summary>Sostituisce i parametri {nome} di un template di route.</summary>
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

/// <summary>Nomi dei tool MCP (contracts/mcp-tools.md).</summary>
public static class McpToolNames
{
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

    public static IReadOnlyList<string> All { get; } =
    [
        Join, WhoAmI, ListMembers, SetStatus, SendMessage, ReadInbox, AckMessages, WaitForMessages,
        GetThread, Ask, Answer, ListTasks, GetTask, CreateTask, ClaimTask, AssignTask, UpdateTaskStatus,
        PublishContract, GetContract, ListContracts, SubscribeContract, ReserveFiles, ReleaseFiles,
        ListReservations,
    ];
}
