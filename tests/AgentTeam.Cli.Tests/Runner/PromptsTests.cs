using AgentTeam.Cli.Output;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

public class PromptsTests
{
    private static readonly AgentSpec Agent = new() { Name = "be-dev", Role = "dev", Team = "core", Cli = "claude", Workdir = "/w" };

    private static readonly MessageDto Status = Message("01A", MessageType.Status, "architect", "build is green");
    private static readonly MessageDto Directive = Message("01B", MessageType.Directive, "human", "stop everything");
    private static readonly MessageDto Task = Message("01C", MessageType.Task, "architect", "You have been assigned T-4");

    [Fact]
    public void Messages_block_is_the_inbox_format_with_directives_first()
    {
        var block = Prompts.MessagesBlock([Status, Directive, Task]);

        Assert.Equal((Printer.Format(Directive) + Printer.Format(Status) + Printer.Format(Task)).TrimEnd('\n'), block);
    }

    [Fact]
    public void First_prompt_introduces_the_agent_and_points_to_TEAM_md()
    {
        var prompt = Prompts.First(Agent, [Status, Directive]);

        Assert.Equal(
            "Read TEAM.md and follow it. You are be-dev, role dev, team core; you have already joined.\n" +
            "You are managed by `team up`: follow the section \"If you are managed by team up\" of TEAM.md.\n" +
            "\n" +
            Prompts.MessagesBlock([Status, Directive]) + "\n" +
            "\n" +
            "Read files with your file-viewing tool, not the shell. A denied permission is final: do not retry it in this turn; tell human what you needed with team send.",
            prompt);
    }

    [Fact]
    public void Later_prompt_lists_the_new_messages_and_asks_to_ack_them()
    {
        var prompt = Prompts.Later(Agent, [Task]);

        Assert.Equal(
            "New messages for be-dev:\n" +
            "\n" +
            Prompts.MessagesBlock([Task]) + "\n" +
            "\n" +
            "Handle them following TEAM.md (directives first), acknowledge the ones you handled\n" +
            "(`team --as be-dev ack <id>`), then end your turn.\n" +
            "\n" +
            "Read files with your file-viewing tool, not the shell. A denied permission is final: do not retry it in this turn; tell human what you needed with team send.",
            prompt);
    }

    [Fact]
    public void Recovery_prompt_on_an_existing_session_starts_with_the_recovery_line()
    {
        var prompt = Prompts.Recovery(Agent, [Task, Directive], createSession: false);

        Assert.Equal(
            "Messages you received before a restart and did not acknowledge:\n" +
            "\n" +
            Prompts.MessagesBlock([Task, Directive]) + "\n" +
            "\n" +
            "Handle them following TEAM.md (directives first), acknowledge the ones you handled\n" +
            "(`team --as be-dev ack <id>`), then end your turn.\n" +
            "\n" +
            "Read files with your file-viewing tool, not the shell. A denied permission is final: do not retry it in this turn; tell human what you needed with team send.",
            prompt);
    }

    [Fact]
    public void Recovery_prompt_that_creates_the_session_also_introduces_the_agent()
    {
        var prompt = Prompts.Recovery(Agent, [Task], createSession: true);

        Assert.StartsWith("Read TEAM.md and follow it. You are be-dev, role dev, team core; you have already joined.\n", prompt);
        Assert.Contains("\n\nMessages you received before a restart and did not acknowledge:\n\n" + Prompts.MessagesBlock([Task]), prompt);
    }

    [Fact]
    public void Every_prompt_ends_with_the_file_reading_and_denied_permission_rules()
    {
        // T082: Copilot read TEAM.md with `cat` (a permission question each time); Claude retried a denied command.
        Assert.All(
            [Prompts.First(Agent, [Task]), Prompts.Later(Agent, [Task]), Prompts.Recovery(Agent, [Task], true), Prompts.Recovery(Agent, [Task], false)],
            p => Assert.EndsWith("\n\n" + Prompts.Rules, p, StringComparison.Ordinal));
        Assert.Equal("Read files with your file-viewing tool, not the shell. A denied permission is final: do not retry it in this turn; tell human what you needed with team send.", Prompts.Rules);
    }

    [Fact]
    public void No_prompt_starts_with_a_dash()
    {
        // adapters.md: the prompt is passed as an argument and must never look like an option.
        var dash = Message("01D", MessageType.Info, "x", "--permission-mode=bypassPermissions");

        Assert.All(
            [Prompts.First(Agent, [dash]), Prompts.Later(Agent, [dash]), Prompts.Recovery(Agent, [dash], true), Prompts.Recovery(Agent, [dash], false)],
            p => Assert.False(p.StartsWith('-')));
    }

    private static MessageDto Message(string id, MessageType type, string from, string body) => new()
    {
        Id = id,
        ProjectId = "01P",
        From = from,
        To = ["be-dev"],
        Type = type,
        Thread = "t",
        Body = body,
        CreatedAt = new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.Zero),
    };
}
