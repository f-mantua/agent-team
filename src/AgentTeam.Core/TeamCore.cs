using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Boards;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;

namespace AgentTeam.Core;

/// <summary>
/// Core composition root: one instance per server process. The adapters (REST, MCP, in-process CLI)
/// use only these services.
/// </summary>
public sealed class TeamCore
{
    public TeamCore(ITeamStore store, TimeProvider? time = null, int messagesPerMinute = 60)
    {
        Store = store;
        Time = time ?? TimeProvider.System;
        Ids = new UlidGenerator(Time);
        Tokens = new TokenService();
        Admission = new AdmissionService(store, Tokens, Time);
        Notifier = new InboxNotifier();
        EventStream = new EventStream();
        Events = new EventService(store, Time, Ids, EventStream);
        Projects = new ProjectService(store, Time, Ids, Tokens, Events);
        Boards = new TaskBoardResolver(store);
        Agents = new AgentService(store, Time, Tokens, Notifier, Events);
        Teams = new TeamService(store, Time, Agents);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(messagesPerMinute);
        Sessions = new SessionPolicy(store, Tokens, Time, messagesPerMinute);
        Messaging = new MessagingService(store, Time, Ids, Notifier, Events, Sessions);
        Questions = new QuestionService(store, Time, Notifier, Messaging, Events);
        Permissions = new PermissionService(store, Time, Ids, Agents, Messaging, Events);
        Tasks = new TaskService(store, Time, Ids, Boards, Messaging, Events);
        Releases = new ReleaseService(store, Time, Events);
        PullRequests = new PullRequestService(store, Time, Ids, Events);
        MergeReports = new MergeReportService(store, Time, Events);
        Contracts = new ContractService(store, Time, Messaging, Events);
        Reservations = new ReservationService(store, Time, Ids, Events);
        WebBoard = new WebBoardService(store, Time, Tokens, Agents, Boards);
        Usage = new UsageService(store, Time, Messaging);
        RunnerLog = new RunnerLogService(store, Events);
        Comments = new CommentService(store, Time, Ids, Boards, Messaging, Events);
    }

    public SessionPolicy Sessions { get; }
    public AdmissionService Admission { get; }
    public ITeamStore Store { get; }
    public TimeProvider Time { get; }
    public IIdGenerator Ids { get; }
    public ITokenService Tokens { get; }
    public IInboxNotifier Notifier { get; }
    public EventStream EventStream { get; }
    public EventService Events { get; }
    public ProjectService Projects { get; }
    public TaskBoardResolver Boards { get; }
    public AgentService Agents { get; }
    public TeamService Teams { get; }
    public MessagingService Messaging { get; }
    public QuestionService Questions { get; }
    public PermissionService Permissions { get; }
    public TaskService Tasks { get; }
    public ReleaseService Releases { get; }
    public PullRequestService PullRequests { get; }
    public MergeReportService MergeReports { get; }
    public ContractService Contracts { get; }
    public ReservationService Reservations { get; }
    /// <summary>The human's web board (not to be confused with <see cref="Boards"/>, the task board providers).</summary>
    public WebBoardService WebBoard { get; }
    public UsageService Usage { get; }
    public RunnerLogService RunnerLog { get; }
    public CommentService Comments { get; }
}
