using System.Text.Json;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

/// <summary>
/// HOTFIX-005 (10): what agents write reaches the human's terminal; control, bidi and invisible characters are shown as
/// \uXXXX (PermitDecision.Quote's rules), line breaks and tabs kept.
/// </summary>
public class TerminalTextTests
{
    static string Through(params string[] writes)
    {
        var inner = new StringWriter();
        using var writer = new TerminalWriter(inner);
        foreach (var w in writes)
            writer.Write(w);
        writer.Flush();
        return inner.ToString();
    }

    [Theory]
    [InlineData("a\u001b[31mb", "a\\u001b[31mb")]
    [InlineData("x‮y​", "x\\u202ey\\u200b")]
    [InlineData("c1\u009b2J", "c1\\u009b2J")]
    [InlineData("l1\nl2\tx", "l1\nl2\tx")]
    [InlineData("a\r\nb", "a\r\nb")]
    [InlineData("a\rb", "a\\u000db")]
    [InlineData("nul\0", "nul\\u0000")]
    [InlineData("ok 😀 è", "ok 😀 è")]
    public void Unsafe_characters_become_visible_escapes(string text, string shown) => Assert.Equal(shown, Through(text));

    [Fact]
    public void Pairs_split_across_writes_are_kept()
    {
        // A lone surrogate (not in InlineData: xUnit would serialize it as U+FFFD).
        Assert.Equal("lone \\ud800 x", Through("lone \ud800 x"));
        Assert.Equal("\\udc00", Through("\udc00"));
        Assert.Equal("😀", Through("\ud83d", "\ude00"));
        Assert.Equal("a\r\nb", Through("a\r", "\nb"));
        Assert.Equal("a\\u000d", Through("a\r"));
    }

    [Fact]
    public async Task Inbox_and_thread_show_an_agent_s_escape_sequences_as_text()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.RunAsync("--as", "dev-1", "send", "human", "done\u001b[2J\u001b]0;pwned\u0007 ‮exe.txt", "--thread", "t1");

        var inbox = await h.RunAsync("inbox");
        var thread = await h.RunAsync("thread", "t1");
        var json = await h.RunAsync("inbox", "--json");

        Assert.All([inbox.Out, thread.Out], o =>
        {
            Assert.Contains("done\\u001b[2J\\u001b]0;pwned\\u0007 \\u202eexe.txt", o, StringComparison.Ordinal);
            Assert.DoesNotContain(o, c => c == '\u001b' || c == '‮' || c == '\u0007');
        });
        // JSON output stays valid and means the same.
        Assert.Equal("done\u001b[2J\u001b]0;pwned\u0007 ‮exe.txt", JsonSerializer.Deserialize<List<MessageDto>>(json.Out, TeamJson.Options)!.Single().Body);
    }
}
