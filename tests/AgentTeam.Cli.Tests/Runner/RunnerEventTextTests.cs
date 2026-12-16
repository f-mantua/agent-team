using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>T-17 step 1: one log.jsonl line as readable text (was LogsCommand.LogPrinter).</summary>
public class RunnerEventTextTests
{
    private static JsonObject Entry(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Turn_start_and_end_are_summarised()
    {
        Assert.Equal("turn 3 started (2 messages)",
            RunnerEventText.Describe(Entry("""{"kind":"runner","event":"turn_start","turn":3,"messages":["a","b"]}"""), null));
        Assert.Equal("turn 1 started (1 message)",
            RunnerEventText.Describe(Entry("""{"kind":"runner","event":"turn_start","turn":1,"messages":["a"]}"""), null));
        Assert.Equal("turn 3 ended: ok, exit 0, 1.5 s",
            RunnerEventText.Describe(Entry("""{"kind":"runner","event":"turn_end","turn":3,"outcome":"ok","exitCode":0,"durationMs":1500}"""), null));
    }

    [Fact]
    public void Other_events_list_their_fields_on_one_line()
    {
        Assert.Equal("stop_requested now=true by=a b",
            RunnerEventText.Describe(Entry("""{"ts":"x","kind":"runner","event":"stop_requested","now":true,"by":"a\nb"}"""), null));
    }

    [Fact]
    public void Cli_lines_go_through_the_adapter_and_notices_are_hidden()
    {
        Assert.Equal("ADAPTED hi", RunnerEventText.Describe(Entry("""{"kind":"cli","line":"hi"}"""), l => "ADAPTED " + l));
        Assert.Equal("a b", RunnerEventText.Describe(Entry("""{"kind":"cli","line":"a\nb"}"""), null));
        Assert.Null(RunnerEventText.Describe(Entry("""{"kind":"cli","line":"Skipped workspace MCP servers (untrusted)"}"""), null));
        Assert.Equal("stderr: boom", RunnerEventText.Describe(Entry("""{"kind":"cli_err","line":"boom"}"""), null));
        Assert.Null(RunnerEventText.Describe(Entry("""{"kind":"cli_err","line":"  "}"""), null));
        Assert.Null(RunnerEventText.Describe(Entry("""{"kind":"other"}"""), null));
    }

    [Fact]
    public void Format_prefixes_the_local_time_and_skips_what_it_cannot_read()
    {
        var at = new DateTimeOffset(2026, 12, 11, 20, 0, 5, TimeSpan.Zero).ToLocalTime().ToString("HH:mm:ss");

        Assert.Equal($"{at}  stderr: x", RunnerEventText.Format("""{"ts":"2026-12-11T20:00:05Z","kind":"cli_err","line":"x"}""", null));
        Assert.Equal("--:--:--  stderr: x", RunnerEventText.Format("""{"kind":"cli_err","line":"x"}""", null));
        Assert.Null(RunnerEventText.Format("not json", null));
        Assert.Null(RunnerEventText.Format("""{"kind":"other"}""", null));
    }
}
