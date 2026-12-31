using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

public enum SessionIdSource { Runner, Cli }

/// <summary>Capabilities used when validating an agent and starting its runner. Arguments stay in the adapter.</summary>
public sealed record ProviderDescriptor(
    string Id,
    CliKind Kind,
    SessionIdSource Session,
    bool CanAskPermission,
    bool SupportsReasoningEffort = false,
    bool RequiresCopilotHook = false);
