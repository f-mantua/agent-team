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
            "Read files with your file-viewing tool, not the shell. Run team only as `team --as be-dev …`: any other form needs a permission question, and another name after --as is refused. A denied permission is final: do not retry it in this turn; tell human what you needed with `team --as be-dev send human`.",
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
            "Read files with your file-viewing tool, not the shell. Run team only as `team --as be-dev …`: any other form needs a permission question, and another name after --as is refused. A denied permission is final: do not retry it in this turn; tell human what you needed with `team --as be-dev send human`.",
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
            "Read files with your file-viewing tool, not the shell. Run team only as `team --as be-dev …`: any other form needs a permission question, and another name after --as is refused. A denied permission is final: do not retry it in this turn; tell human what you needed with `team --as be-dev send human`.",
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
            p => Assert.EndsWith("\n\n" + Prompts.Rules(Agent), p, StringComparison.Ordinal));
        Assert.Equal("Read files with your file-viewing tool, not the shell. Run team only as `team --as be-dev …`: any other form needs a permission question, and another name after --as is refused. A denied permission is final: do not retry it in this turn; tell human what you needed with `team --as be-dev send human`.", Prompts.Rules(Agent));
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

    // PR #14 second review (item 6): one -p argument must stay well under Linux's 128 KiB per-argument limit.
    private static int Bytes(string s) => System.Text.Encoding.UTF8.GetByteCount(s);

    private static string Later(IReadOnlyList<MessageDto> m) => Prompts.Later(Agent, m);

    [Fact]
    public void A_batch_is_cut_where_its_prompt_would_pass_the_bound_and_the_rest_waits()
    {
        var big = new string('a', 50 * 1024);
        var batch = new[] { Message("01A", MessageType.Info, "x", big), Message("01B", MessageType.Info, "x", big), Message("01C", MessageType.Info, "x", "small") };

        var (taken, rest) = Prompts.Fit(batch, Later, Prompts.MaxPromptBytes);

        Assert.Equal(96 * 1024, Prompts.MaxPromptBytes);
        Assert.Equal(["01A"], taken.Select(m => m.Id));
        Assert.Equal(["01B", "01C"], rest.Select(m => m.Id));
        Assert.Equal(big, taken[0].Body);
        Assert.True(Bytes(Later(taken)) <= Prompts.MaxPromptBytes);
    }

    [Fact]
    public void Directives_are_taken_first_when_the_batch_is_cut()
    {
        var big = new string('a', 60 * 1024);
        var batch = new[] { Message("01A", MessageType.Info, "x", big), Message("01B", MessageType.Directive, "human", big) };

        var (taken, rest) = Prompts.Fit(batch, Later, Prompts.MaxPromptBytes);

        Assert.Equal(["01B"], taken.Select(m => m.Id));
        Assert.Equal(["01A"], rest.Select(m => m.Id));
    }

    [Fact]
    public void A_batch_that_fits_is_left_whole()
    {
        var (taken, rest) = Prompts.Fit([Status, Directive, Task], Later, Prompts.MaxPromptBytes);

        Assert.Equal([Status, Directive, Task], taken);
        Assert.Empty(rest);
    }

    [Fact]
    public void A_single_message_over_the_bound_is_cut_with_a_line_saying_so()
    {
        var huge = Message("01A", MessageType.Info, "x", string.Concat(Enumerable.Repeat("é😀", 40 * 1024)));
        var other = Message("01B", MessageType.Info, "x", "small");

        var (taken, rest) = Prompts.Fit([huge, other], Later, Prompts.MaxPromptBytes);

        var cut = Assert.Single(taken);
        Assert.Equal("01A", cut.Id);
        Assert.EndsWith("\n" + Prompts.TruncatedLine, cut.Body, StringComparison.Ordinal);
        Assert.StartsWith(cut.Body[..^(Prompts.TruncatedLine.Length + 1)], huge.Body, StringComparison.Ordinal);
        Assert.False(char.IsHighSurrogate(cut.Body[^(Prompts.TruncatedLine.Length + 2)]), "no half surrogate pair");
        Assert.True(Bytes(Later(taken)) <= Prompts.MaxPromptBytes);
        Assert.True(Bytes(Later(taken)) > Prompts.MaxPromptBytes - 64, "cut no shorter than needed");
        Assert.Equal(["01B"], rest.Select(m => m.Id));
        Assert.Equal("message truncated: read it whole with team inbox", Prompts.TruncatedLine);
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
