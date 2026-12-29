using System.Text.RegularExpressions;

namespace AgentTeam.Contracts;

/// <summary>Session, invitation, board and admin secrets are all 32 random bytes in unpadded base64url.
/// Match whole values even when the writer (e.g. a permit hook) has no access to the credential store.
/// Keep longer identifiers such as SHA-256 digests intact.</summary>
public static partial class SecretRedaction
{
    [GeneratedRegex(@"(?<![A-Za-z0-9_-])[A-Za-z0-9_-]{43}(?![A-Za-z0-9_-])")]
    private static partial Regex Credential();

    public static string Clean(string text) => Credential().Replace(text, "[redacted]");
}
