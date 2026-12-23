using AgentTeam.Cli.Runner;
using System.Text.Json;

namespace AgentTeam.Cli.Tests;

public class UsageTests
{
    [Theory]
    [InlineData(true, """{"type":"result","subtype":"success","usage":{"input_tokens":10,"cache_read_input_tokens":650000,"cache_creation_input_tokens":4,"output_tokens":5}}""",650019)]
    [InlineData(false, """{"type":"turn.completed","usage":{"input_tokens":30,"cached_input_tokens":20,"output_tokens":5}}""",35)]
    public void Normalizes_cache_once(bool claude, string line, int total)
    {
        ICliAdapter adapter = claude ? new ClaudeAdapter() : new CodexAdapter();
        var report = JsonSerializer.SerializeToElement(adapter.Summarize([line], [], 0));
        Assert.Equal(total, report.GetProperty("Tokens").GetProperty("Total").GetInt32());
        Assert.Equal(10, report.GetProperty("Tokens").GetProperty("Input").GetInt32());
    }
}
