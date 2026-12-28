using System.Text.RegularExpressions;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Console.Model;

/// <summary>
/// A permission question on a list row or in the "For you" box: without the fixed words of <see cref="PermissionQuestion"/>,
/// which would take the room of the request. The dialog has the text as sent.
/// </summary>
public static partial class RequestText
{
    private const string Split = "Answer yes or no. " + PermissionQuestion.RequestFollows + " " + ConsoleText.LineBreak + " ";

    /// <summary>
    /// <paramref name="body"/> on one safe line. The words go only when they are exactly those, for this agent, and appear
    /// once: the agent writes both its request and its reason, and with our words in either nobody can tell where the
    /// request starts. The reason why the human is asked stays, before the request.
    /// </summary>
    public static string Short(string body, string agent)
    {
        var line = ConsoleText.SafeOneLine(body);
        var at = line.IndexOf(Split, StringComparison.Ordinal);
        if (at < 0 || line.IndexOf(Split, at + 1, StringComparison.Ordinal) >= 0
            || Start().Match(line[..at]) is not { Success: true } start || start.Groups["agent"].Value != agent)
        {
            return line;
        }
        var request = line[(at + Split.Length)..];
        return start.Groups["why"].Value + (request.StartsWith("tool ", StringComparison.Ordinal) ? request["tool ".Length..] : request);
    }

    [GeneratedRegex(@"\APermission request from (?<agent>\S+) \([A-Za-z0-9_.-]+\)\. (?<why>(Why you: .+\. )?)\z")]
    private static partial Regex Start();
}
