using System.Text.Json.Serialization;

namespace AgentTeam.Contracts;

public sealed record UsageTokens(long? Input, long? CacheRead, long? CacheWrite, long? Output, long? Total);
public sealed record UsageHold(string Reason, DateTimeOffset? RetryAt);
public sealed record UsageSummary(UsageTokens Tokens, decimal? EstimatedUsd, long? ContextTokens,
    int TurnsToday, int TurnsLastHour, IReadOnlyDictionary<string, string> Coverage, IReadOnlyList<UsageHold> Holds);
public sealed record UsageSnapshot(DateTimeOffset AsOf, IReadOnlyDictionary<string, UsageSummary> Agents, UsageSummary? Project);
public sealed record UsageLimits(long? TokensPerHour = null, long? TokensPerDay = null,
    decimal? UsdPerHour = null, decimal? UsdPerDay = null);
public sealed record UsagePolicy(long Revision = 0, UsageLimits? Limits = null, long? RotateAbove = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AttemptStart(string Provider, string? Session, bool Fresh, long PolicyRevision = 0);
public sealed record Admission(bool Admitted, IReadOnlyList<UsageHold> Holds);
public sealed record AttemptFinish(DateTimeOffset CompletedAt, string State, string? Session = null,
    UsageTokens? Tokens = null, long? ContextTokens = null, decimal? CumulativeUsd = null,
    bool ClaudeLimit = false, DateTimeOffset? ResetAt = null);
