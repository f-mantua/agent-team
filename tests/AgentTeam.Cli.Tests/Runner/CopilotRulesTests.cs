using System.Text.Json;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// The subset of Copilot's allow rules that `team permit` matches itself (specs/005 contracts/permit.md).
/// A match only makes permit stay silent: Copilot then applies the same rule with its own matcher, so a
/// match never grants more than Copilot would; a miss only asks the human.
/// </summary>
public class CopilotRulesTests
{
    static JsonElement Input(string json) => JsonDocument.Parse(json).RootElement.Clone();

    static JsonElement Shell(string command) => Input(JsonSerializer.Serialize(new { command }));

    [Theory]
    // shell: every command
    [InlineData("shell", "git push origin main", true)]
    // shell(cmd): the command name (first word, or first two for tools with subcommands)
    [InlineData("shell(ls)", "ls -la", true)]
    [InlineData("shell(ls)", "lsof", false)]
    [InlineData("shell(git push)", "git push origin main", true)]
    [InlineData("shell(git push)", "git pull", false)]
    [InlineData("shell(gh pr)", "gh pr create --fill", true)]
    [InlineData("shell(dotnet build)", "dotnet build -c Release", true)]
    [InlineData("shell(dotnet build)", "dotnet test", false)]
    [InlineData("shell(npm test)", "npm test", true)]
    [InlineData("shell(git)", "git", true)]
    // shell(cmd:*): that command and anything after it
    [InlineData("shell(git:*)", "git push", true)]
    [InlineData("shell(git:*)", "gitea serve", false)]
    [InlineData("shell(dotnet build:*)", "dotnet build src/App.csproj", true)]
    [InlineData("shell(dotnet build:*)", "dotnet test", false)]
    [InlineData("shell(team:*)", "team --as dev inbox --ack", true)]
    [InlineData("shell(team:*)", "teamcity", false)]
    // whitespace around the command does not matter
    [InlineData("shell(git push)", "  git   push  ", true)]
    public void Shell_rules(string rule, string command, bool expected) =>
        Assert.Equal(expected, CopilotRules.Matches(rule, "bash", Shell(command)));

    [Fact]
    public void Shell_rules_match_powershell_too() =>
        Assert.True(CopilotRules.Matches("shell(Get-ChildItem)", "powershell", Shell("Get-ChildItem -Recurse")));

    [Theory]
    [InlineData("write", "create", """{"path":"/work/shop/a.txt"}""", true)]
    [InlineData("write", "edit", """{"path":"src/a.cs"}""", true)]
    [InlineData("write(.env)", "create", """{"path":"/work/shop/.env"}""", true)]
    [InlineData("write(.env)", "create", """{"path":"/work/shop/.env.local"}""", false)]
    [InlineData("write(src/**)", "edit", """{"path":"/work/shop/src/a/b.cs"}""", true)]
    [InlineData("write(src/**)", "edit", """{"path":"/work/shop/test/a.cs"}""", false)]
    [InlineData("write(reports/*/output.txt)", "create", """{"path":"reports/a/output.txt"}""", true)]
    [InlineData("write(reports/*/output.txt)", "create", """{"path":"reports/a/b/output.txt"}""", false)]
    [InlineData("write(*.md)", "create", """{"fileName":"C:\\work\\README.md"}""", true)]
    [InlineData("write(/work/shop/a.txt)", "create", """{"path":"/work/shop/a.txt"}""", true)]
    [InlineData("write(/work/shop/a.txt)", "create", """{"path":"/other/work/shop/a.txt"}""", false)]
    [InlineData("write(a?.txt)", "create", """{"path":"ab.txt"}""", true)]
    // a write rule never covers a shell command, a write without a path is not matched by a scoped rule
    [InlineData("write", "bash", """{"command":"echo hi > a.txt"}""", false)]
    [InlineData("write(src/**)", "create", """{}""", false)]
    // T-22: a path with a trailing line break is not the file the rule names (.NET `$` matched before a final \n)
    [InlineData("write(*.md)", "create", """{"path":"README.md\n"}""", false)]
    [InlineData("write(/work/shop/a.txt)", "create", """{"path":"/work/shop/a.txt\n"}""", false)]
    public void Write_rules(string rule, string tool, string input, bool expected) =>
        Assert.Equal(expected, CopilotRules.Matches(rule, tool, Input(input)));

    [Theory]
    [InlineData("github-mcp-server", "github-mcp-server-get_issue", true)]
    [InlineData("github-mcp-server", "github-mcp-server/get_issue", true)]
    [InlineData("github-mcp-server(get_issue)", "github-mcp-server-get_issue", true)]
    [InlineData("github-mcp-server(get_issue)", "github-mcp-server/get_issue", true)]
    [InlineData("github-mcp-server(get_issue)", "github-mcp-server-list_issues", false)]
    [InlineData("github-mcp-server", "bash", false)]
    [InlineData("other", "github-mcp-server-get_issue", false)]
    public void Mcp_rules(string rule, string tool, bool expected) =>
        Assert.Equal(expected, CopilotRules.Matches(rule, tool, Input("{}")));

    [Theory]
    [InlineData("shell")]
    [InlineData("write")]
    [InlineData("github-mcp-server")]
    public void Rules_of_one_kind_do_not_match_another(string rule) =>
        Assert.False(CopilotRules.Matches(rule, "view", Input("""{"path":"a.txt"}""")));

    [Fact]
    public void Unsupported_rules_never_match() =>
        Assert.False(CopilotRules.Matches("url(https://github.com)", "web_fetch", Input("""{"url":"https://github.com"}""")));

    [Fact]
    public void MatchesAny_is_true_when_one_rule_matches()
    {
        Assert.True(CopilotRules.MatchesAny(["shell(npm test)", "shell(git:*)"], "bash", Shell("git status")));
        Assert.False(CopilotRules.MatchesAny(["shell(npm test)"], "bash", Shell("rm -rf /")));
        Assert.False(CopilotRules.MatchesAny([], "bash", Shell("ls")));
    }

    [Fact]
    public void The_recorded_permission_request_is_matched_on_its_command()
    {
        var request = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Runner", "Recorded", "copilot-permission-request.json"))).RootElement;
        var tool = request.GetProperty("toolName").GetString()!;
        var input = request.GetProperty("toolInput");

        Assert.True(CopilotRules.Matches("shell(touch)", tool, input));
        Assert.False(CopilotRules.Matches("shell(rm)", tool, input));
    }

    [Theory]
    [InlineData("shell", true)]
    [InlineData("shell(git push)", true)]
    [InlineData("shell(dotnet build:*)", true)]
    [InlineData("write", true)]
    [InlineData("write(src/**)", true)]
    [InlineData("my_server(my-tool)", true)]
    [InlineData("Bash(git:*)", false)]
    [InlineData("url(https://github.com)", false)]
    [InlineData("read", false)]
    [InlineData("memory", false)]
    [InlineData("shell()", false)]
    [InlineData("", false)]
    [InlineData("shell\n", false)]
    [InlineData("write(src/**)\n", false)]
    [InlineData("my_server\n", false)]
    public void IsSupported_is_the_permit_subset(string rule, bool expected) =>
        Assert.Equal(expected, CopilotRules.IsSupported(rule));
}
