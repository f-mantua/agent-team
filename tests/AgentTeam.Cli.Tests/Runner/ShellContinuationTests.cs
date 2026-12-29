using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// T-79 (case 1 of the T-76 review): Bash removes a backslash-newline before it reads the line, so what is on its two sides
/// is one thing: `$` and `(…)` become a substitution. Only one between two words can be read. Nothing is run here.
/// </summary>
public sealed class ShellContinuationTests : IDisposable
{
    readonly string _work = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("continuation-").FullName);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    AgentSpec Agent(params string[] allow) => new()
    {
        Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Allow = [.. allow], Delegation = new() { Lead = true },
    };

    Classification Classify(string command, params string[] allow) =>
        Classifier.Classify(Agent(allow), PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _work));

    void AssertUnclear(string command, params string[] allow)
    {
        var c = Classify(command, allow);
        Assert.True(c.Route == ActionRoute.Human && c.Category == "unclear" && !c.IsKnownRead, $"{command}: {c}");
    }

    [Theory]
    [InlineData("echo \"$\\\n(git push origin main)\"")]
    [InlineData("echo \"$\\\n(cat .env)\"")]
    [InlineData("echo $\\\n(cat .env)")]
    [InlineData("cat \"$\\\n{PWD}/../other/x\"")]
    [InlineData("echo $\\\nTOKEN")]
    [InlineData("echo \"$\\\nTOKEN\"")]
    [InlineData("echo $\\\n\\\nTOKEN")] // two in a row
    [InlineData("echo \"$\\\n\\\nTOKEN\"")]
    [InlineData("cat $\\\n'.\\x65nv'")]
    [InlineData("cat $\\\n\".env\"")]
    [InlineData("echo z > $\\\n'TE\\x41M.md'")]
    [InlineData("team --as be-dev send lead \"$\\\n(cat .env >&2)\"")]
    public void After_a_dollar_it_is_unclear(string command) => AssertUnclear(command);

    [Theory]
    [InlineData("cat .en\\\nv")]
    [InlineData("cat \".en\\\nv\"")]
    [InlineData("echo \"a \\\nb\"")]
    [InlineData("echo a &\\\n& ls")]
    [InlineData("echo a |\\\n| ls")]
    [InlineData("echo a >\\\n> b")]
    [InlineData("echo a >\\\n&b")]
    [InlineData("cat <\\\n<EOF\nx\nEOF")]
    [InlineData("cat .e{\\\nnv,x}")]
    [InlineData("cat a\\ \\\nb")] // the blank belongs to the word
    [InlineData("\\\nls")]
    public void Inside_a_word_a_quote_or_an_operator_it_is_unclear(string command) => AssertUnclear(command);

    [Fact]
    public void An_allow_rule_does_not_cover_it() => AssertUnclear("echo \"$\\\n(git push origin main)\"", "Bash(echo:*)");

    [Theory]
    [InlineData("ls \\\n  -l \\\n  src", ActionRoute.Lead, "")]
    [InlineData("ls\t\\\n\\\n-l", ActionRoute.Lead, "")]
    [InlineData("ls && \\\n  git push", ActionRoute.Human, "push")]
    [InlineData("ls > \\\n../x", ActionRoute.Human, "delete-outside")]
    public void Between_two_words_it_is_read(string command, ActionRoute route, string category)
    {
        var c = Classify(command);

        Assert.True(c.Route == route && (c.Category ?? "") == category, $"{command}: {c}");
    }

    [Fact]
    public void In_single_quotes_it_is_text() => Assert.True(Classify("echo '$\\\n(x)'").IsKnownRead);

    [Theory]
    [InlineData("echo \"$\\\n(git push origin main)\"")]
    [InlineData("echo $\\\nTOKEN")]
    public async Task The_hook_of_Claude_asks(string command)
    {
        var input = JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command }, cwd = _work });

        Assert.NotNull(await ClaudeHookReply.RunAsync(input, () => Agent(), TimeSpan.FromSeconds(20)));
    }
}
