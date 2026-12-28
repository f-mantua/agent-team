namespace AgentTeam.Contracts;

/// <summary>
/// When the human's answer to a permission question is a yes (specs/005 contracts/permit.md): the whole answer is one yes
/// word, case, surrounding spaces and trailing punctuation aside (HOTFIX-005: "yes but not rm" is a no). Read by `team
/// permit` and, for 010, by the server: defined once, here.
/// </summary>
public static class YesAnswer
{
    private static readonly HashSet<string> Words = new(StringComparer.Ordinal) { "yes", "y", "si", "sì", "ok" };

    public static bool IsYes(string answer) =>
        Words.Contains(answer.Trim().TrimEnd('.', ',', '!', ';', ':').Trim().ToLowerInvariant());
}
