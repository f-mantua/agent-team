using AgentTeam.Contracts;

namespace AgentTeam.Core.Services;

/// <summary>Server rules for reported provider ids and the registered CLI kinds of agents.</summary>
internal sealed record ProviderPolicy(bool Tokens, bool Usd, bool SharesHold)
{
    internal const string SharedScope = "@claude";
    private static readonly ProviderPolicy Claude = new(Tokens: true, Usd: true, SharesHold: true);
    private static readonly ProviderPolicy Codex = new(Tokens: true, Usd: false, SharesHold: false);
    private static readonly ProviderPolicy Other = new(Tokens: false, Usd: false, SharesHold: false);

    internal static ProviderPolicy For(string id) => id switch
    {
        "claude" => Claude,
        "codex" => Codex,
        _ => Other,
    };

    internal static string IdOf(CliKind kind) => kind.ToString().ToLowerInvariant();
    internal static ProviderPolicy For(CliKind kind) => For(IdOf(kind));

    internal bool Accepts(UsageLimits limits) =>
        Tokens && (Usd || (limits.UsdPerDay is null && limits.UsdPerHour is null));

    internal bool IsHeld(string name, IReadOnlySet<string> scopes) =>
        scopes.Contains(name) || (SharesHold && scopes.Contains(SharedScope));
}
