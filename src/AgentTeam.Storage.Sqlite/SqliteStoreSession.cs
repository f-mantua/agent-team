using AgentTeam.Core.Abstractions;
using AgentTeam.Storage.Sqlite.Repositories;

namespace AgentTeam.Storage.Sqlite;

/// <summary>A session's repositories, all on the same connection and transaction.</summary>
internal sealed class SqliteStoreSession(SqliteDb db) : IStoreSession
{
    public Core.ISessionRepository Sessions { get; } = new SessionRepository(db);
    public Core.IAdmissionRepository Admission { get; } = new AdmissionRepository(db);
    public IProjectRepository Projects { get; } = new SqliteProjectRepository(db);
    public ITeamRepository Teams { get; } = new SqliteTeamRepository(db);
    public IAgentRepository Agents { get; } = new SqliteAgentRepository(db);
    public IMessageRepository Messages { get; } = new SqliteMessageRepository(db);
    public IQuestionRepository Questions { get; } = new SqliteQuestionRepository(db);
    public ITaskRepository Tasks { get; } = new SqliteTaskRepository(db);
    public IContractRepository Contracts { get; } = new SqliteContractRepository(db);
    public IReservationRepository Reservations { get; } = new SqliteReservationRepository(db);
    public IEventRepository Events { get; } = new SqliteEventRepository(db);
    public ICommentRepository Comments { get; } = new SqliteCommentRepository(db);
    public IUsageRepository Usage { get; } = new SqliteUsageRepository(db);
    public IRunnerLogRepository RunnerLog { get; } = new SqliteRunnerLogRepository(db);
    public IPermissionRepository Permissions { get; } = new SqlitePermissionRepository(db);
    public IPullRequestRepository PullRequests { get; } = new SqlitePullRequestRepository(db);
}
