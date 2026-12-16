namespace AgentTeam.Core.Domain;

/// <summary>
/// Single-line fields (docs/protocol/v1.md §2a, T-18): no line break and no other control character, so a value printed
/// on one line of a terminal or of a prompt cannot start a new line or pass for a header.
/// </summary>
public static class SingleLine
{
    const char LineSeparator = (char)0x2028;
    const char ParagraphSeparator = (char)0x2029;

    /// <summary>C0 (tab included), DEL, C1, LINE SEPARATOR and PARAGRAPH SEPARATOR.</summary>
    public static bool IsBreaking(char c) => char.IsControl(c) || c is LineSeparator or ParagraphSeparator;

    public static bool IsSingleLine(string? value) => value is null || !value.Any(IsBreaking);

    /// <summary>Throws validation_error naming <paramref name="field"/> when <paramref name="value"/> is not single-line.</summary>
    public static void Check(string? value, string field)
    {
        if (!IsSingleLine(value))
        {
            throw TeamException.Validation(
                $"'{field}' must be a single line: no line breaks or control characters.", ("field", field));
        }
    }
}
