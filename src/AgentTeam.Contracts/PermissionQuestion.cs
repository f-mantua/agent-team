namespace AgentTeam.Contracts;

/// <summary>
/// The question that asks the human for a permission, worded once for its two writers: `team permit` (specs/005
/// contracts/permit.md) and, for 010, the server. The request was written by the agent: it comes last, alone on its line, so
/// nothing in it can pass for the words around it. It must have no line breaks (the callers see to it).
/// </summary>
public static class PermissionQuestion
{
    public const string RequestFollows = "The request, all of the last line, as the agent wrote it:";

    /// <param name="why">Why the human is asked, when there is something to say; text of the agent already quoted.</param>
    public static string Body(string agent, string cli, string request, string? why = null) =>
        $"Permission request from {agent} ({cli}). {(why is null ? "" : $"Why you: {why}. ")}Answer yes or no. {RequestFollows}\n{request}";
}
