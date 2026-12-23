using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests;

public class ClaudeLimitTests
{
    [Fact]
    public void Only_provider_failure_can_pause()
    {
        const string message = "You've hit your 5-hour limit · resets 3pm (Europe/Rome)";
        TurnReport Report(bool failed, string text) => new ClaudeAdapter().Summarize(
            [System.Text.Json.JsonSerializer.Serialize(new { type = "result", subtype = "success", is_error = failed, result = text })], [], 0);
        Assert.Null(Report(false, message).LimitReset);
        Assert.Null(Report(true, "quoted: " + message).LimitReset);
        Assert.Null(Report(true, "ordinary error").LimitReset);
        Assert.Equal("3pm (Europe/Rome)", Report(true, message).LimitReset);
    }

    [Fact]
    public void Midnight_rollover_dst_and_unknown_zone()
    {
        var now = DateTimeOffset.Parse("2026-10-24T22:30:00Z");
        Assert.Equal(now.AddHours(2), ClaudeAdapter.ResetAt("12:30am (UTC)", now));
        Assert.Null(ClaudeAdapter.ResetAt("02:30 (Europe/Rome)", now));
        Assert.Null(ClaudeAdapter.ResetAt("02:30 (Europe/Rome)", DateTimeOffset.Parse("2026-03-28T23:00:00Z")));
        Assert.Null(ClaudeAdapter.ResetAt("01:00 (Unknown/Zone)", now));
        Assert.Null(ClaudeAdapter.ResetAt("no time", now));
    }
}
