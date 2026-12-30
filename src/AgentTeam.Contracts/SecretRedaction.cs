using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentTeam.Contracts;

/// <summary>Session, invitation, board and admin secrets are 32 bytes in unpadded base64url.
/// Even a single log line can itself contain JSON, terminal colours or encoded URLs.</summary>
public static partial class SecretRedaction
{
    // Only four bits of the final character carry data. Match after escapes as well as delimiters.
    [GeneratedRegex(@"(?:(?<![A-Za-z0-9_-])|(?<=\\[bfnrt]|\\u[0-9a-fA-F]{4}|\\[0-7]{3}|(?:\\x|%25|%)[0-9a-fA-F]{2}|\[[0-9;:?]*[A-Za-z]|\x1B\([A-Za-z]))[A-Za-z0-9_-]{42}[AEIMQUYcgkosw048](?![A-Za-z0-9_-])")]
    private static partial Regex Credential();

    public static string Clean(string text) => Credential().Replace(text, static match =>
    {
        var value = match.Value;
        // Test names and paths also have this length. Include random mixed-case tokens
        // without digits, but preserve ordinary sentence-case identifiers.
        return value.Any(char.IsAsciiLetterLower) && value.Any(char.IsAsciiLetterUpper) &&
            (value.Any(char.IsAsciiDigit) || value.Count(char.IsAsciiLetterUpper) >= 4)
            ? "[redacted]" : value;
    });

    public static string ErrorJson(TeamErrorDto error) =>
        CleanObject(JsonSerializer.SerializeToNode(error, TeamJson.Options)!.AsObject()).ToJsonString(TeamJson.Options);

    /// <summary>Scrub a private copy before encoding it, preserving non-string JSON values.</summary>
    public static JsonObject CleanObject(JsonObject source)
    {
        var copy = source.DeepClone().AsObject();
        Visit(copy);
        return copy;
    }

    private static void Visit(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToArray())
                {
                    var masked = Clean(key);
                    if (masked != key)
                    {
                        // Different keys may redact to the same name, including a literal "[redacted]".
                        var unique = masked;
                        for (var suffix = 2; obj.ContainsKey(unique); suffix++)
                            unique = $"{masked}#{suffix}";
                        obj.Remove(key);
                        obj.Add(unique, child);
                    }
                    Visit(child);
                }
                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++) Visit(array[i]);
                break;
            case JsonValue value when value.TryGetValue<string>(out var text):
                var clean = Clean(text);
                if (clean != text) value.ReplaceWith(clean);
                break;
        }
    }
}
