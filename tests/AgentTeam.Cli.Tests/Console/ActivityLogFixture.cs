using System.Text.Json.Nodes;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Tests.Console;

internal static class ActivityLogFixture
{
    internal static RunnerFiles Create(TempDirs dirs, string cli, TimeProvider? time = null)
    {
        var files = RunnerFiles.For(dirs.DataDir, "p1", "be-dev", time);
        files.EnsureDirectory();
        files.WriteAgent(new RunnerAgent("p1", "http://s", new AgentSpec { Name = "be-dev", Role = "dev", Cli = cli, Workdir = "/w" }));
        return files;
    }

    internal static string Use(string tool, string argument, string value) => new JsonObject
    {
        ["type"] = "assistant",
        ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = tool, ["input"] = new JsonObject { [argument] = value } }) },
    }.ToJsonString();

    /// <summary>As claude writes it: the output twice, in the result and in tool_use_result.</summary>
    internal static string Result(string output, bool error = false) => new JsonObject
    {
        ["type"] = "user",
        ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = output, ["is_error"] = error }) },
        ["tool_use_result"] = new JsonObject { ["stdout"] = output },
    }.ToJsonString();
}
