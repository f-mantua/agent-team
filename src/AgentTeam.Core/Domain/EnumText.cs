using AgentTeam.Contracts;

namespace AgentTeam.Core.Domain;

/// <summary>
/// Parses an enum value written as text by a REST or MCP caller: a single defined name, case and surrounding spaces
/// ignored. Numbers and flag combinations are rejected (Enum.TryParse would accept them).
/// </summary>
public static class EnumText
{
    public static T? ParseOrNull<T>(string? text, string field) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var name = text.Trim();
        var match = Enum.GetNames<T>().FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        return match is not null
            ? Enum.Parse<T>(match)
            : throw TeamException.Validation($"Invalid {field}: '{text}'. Use {Values<T>()}.", ("field", field));
    }

    /// <summary>The accepted values in lower case, e.g. "todo, doing, review, done, blocked".</summary>
    public static string Values<T>() where T : struct, Enum =>
        string.Join(", ", Enum.GetNames<T>().Select(n => n.ToLowerInvariant()));
}
