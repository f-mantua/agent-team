using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Converts option text values into Contracts types, with `validation_error` errors.</summary>
public static class Parsing
{
    public static T Enum<T>(string value, string option, params T[] allowed) where T : struct, Enum
    {
        var candidates = allowed.Length > 0 ? allowed : System.Enum.GetValues<T>();
        foreach (var candidate in candidates)
        {
            if (string.Equals(Printer.Lower(candidate), value.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }
        throw Invalid(option, value, string.Join(", ", candidates.Select(c => Printer.Lower(c))));
    }

    /// <summary>`kind:value[:pushed]`; the value may contain ':' (e.g. URLs).</summary>
    public static RefDto Ref(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == text.Length - 1)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"Invalid ref: '{text}'. Format: kind:value[:pushed] (e.g. branch:feat/login:pushed).",
                new() { ["field"] = "ref" });
        }
        var kind = Enum<RefKind>(text[..colon], "--ref");
        var value = text[(colon + 1)..];
        bool? pushed = null;
        if (value.EndsWith(":pushed", StringComparison.OrdinalIgnoreCase) && value.Length > ":pushed".Length)
        {
            pushed = true;
            value = value[..^":pushed".Length];
        }
        return new RefDto { Kind = kind, Value = value, Pushed = pushed };
    }

    public static IReadOnlyList<string> Recipients(string text)
    {
        var list = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return list.Length > 0 ? list
            : throw new CliException(ErrorCodes.ValidationError, "Specify at least one recipient.", new() { ["field"] = "to" });
    }

    private static CliException Invalid(string option, string value, string allowed) => new(ErrorCodes.ValidationError,
        $"Invalid value for {option}: '{value}'. Allowed values: {allowed}.", new() { ["field"] = option.TrimStart('-') });
}
