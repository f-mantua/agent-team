using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Conversione dei valori testuali delle opzioni nei tipi dei Contracts, con errori `validation_error`.</summary>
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

    /// <summary>`kind:value[:pushed]`; il valore può contenere ':' (es. URL).</summary>
    public static RefDto Ref(string text)
    {
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || colon == text.Length - 1)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"Riferimento non valido: '{text}'. Formato: kind:value[:pushed] (es. branch:feat/login:pushed).",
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
            : throw new CliException(ErrorCodes.ValidationError, "Indica almeno un destinatario.", new() { ["field"] = "to" });
    }

    private static CliException Invalid(string option, string value, string allowed) => new(ErrorCodes.ValidationError,
        $"Valore non valido per {option}: '{value}'. Valori ammessi: {allowed}.", new() { ["field"] = option.TrimStart('-') });
}
