using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// The prompts of the runner's turns (specs/005 contracts/runner.md, "Prompts"): English plain text, always starting
/// with fixed text (never with '-', so the prompt cannot be read as an option).
/// </summary>
public static class Prompts
{
    public const string RecoveryLine = "Messages you received before a restart and did not acknowledge:";

    /// <summary>
    /// Last paragraph of every prompt (T082): reading files through the shell costs a permission question under `ask`,
    /// and retrying a denied command asks human again until the turn times out.
    /// </summary>
    public const string Rules =
        "Read files with your file-viewing tool, not the shell. A denied permission is final: do not retry it in this turn; tell human what you needed with team send.";

    /// <summary>The turn that creates the session.</summary>
    public static string First(AgentSpec agent, IReadOnlyList<MessageDto> messages) =>
        Introduction(agent) + "\n" + MessagesBlock(messages) + "\n\n" + Rules;

    /// <summary>Every later turn on the session.</summary>
    public static string Later(AgentSpec agent, IReadOnlyList<MessageDto> messages) =>
        $"New messages for {agent.Name}:\n\n" + MessagesBlock(messages) + "\n\n" + Closing(agent) + "\n\n" + Rules;

    /// <summary>After a crash during a turn (FR-013): the unacknowledged messages, once.</summary>
    public static string Recovery(AgentSpec agent, IReadOnlyList<MessageDto> messages, bool createSession) =>
        (createSession ? Introduction(agent) + "\n" : "") + RecoveryLine + "\n\n" + MessagesBlock(messages) + "\n\n" + Closing(agent) + "\n\n" + Rules;

    /// <summary>What `team inbox` prints for <paramref name="messages"/>, directives first (otherwise in order).</summary>
    public static string MessagesBlock(IReadOnlyList<MessageDto> messages) =>
        string.Concat(messages.OrderBy(m => m.Type == MessageType.Directive ? 0 : 1).Select(Printer.Format)).TrimEnd('\n');

    private static string Introduction(AgentSpec agent) =>
        $"Read TEAM.md and follow it. You are {agent.Name}, role {agent.Role}, team {agent.Team}; you have already joined.\n" +
        "You are managed by `team up`: follow the section \"If you are managed by team up\" of TEAM.md.\n";

    private static string Closing(AgentSpec agent) =>
        "Handle them following TEAM.md (directives first), acknowledge the ones you handled\n" +
        $"(`team --as {agent.Name} ack <id>`), then end your turn.";
}
