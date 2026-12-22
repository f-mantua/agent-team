using AgentTeam.Contracts;

namespace AgentTeam.Core.Abstractions;

public sealed record UsageAttempt(string Agent, string Id, AttemptStart Start, AttemptFinish? Finish = null, long? MicroUsd = null);
public sealed record UsageSession(string Agent, string Provider, string Session, long? HighWater, long? Context);

public interface IUsageRepository
{
    Task<UsagePolicy> PolicyAsync(string project, string agent);
    Task SavePolicyAsync(string project, string agent, UsagePolicy policy);
    Task<List<(string Scope, UsageHold Hold)>> HoldsAsync(string project);
    Task HoldAsync(string project, string scope, UsageHold hold);
    Task ClearAsync(string project, string scope, string reason);
    Task<UsageAttempt?> FindAsync(string project, string id);
    Task<UsageAttempt?> OpenAsync(string project, string agent);
    Task SaveAsync(string project, UsageAttempt attempt);
    Task<List<UsageAttempt>> WindowAsync(string project, DateTimeOffset since);
    Task<UsageSession?> SessionAsync(string project, string agent, string provider, string session);
    Task<List<UsageSession>> LatestAsync(string project);
    Task SaveSessionAsync(string project, UsageSession session);
    /// <summary>The agent has no latest session any more (it rotated): its context is unknown until the next finish.</summary>
    Task RetireLatestAsync(string project, string agent);
}
