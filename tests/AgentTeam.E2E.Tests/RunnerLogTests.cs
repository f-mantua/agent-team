using System.Text.Json.Nodes;

namespace AgentTeam.E2E.Tests;

internal static class ScenarioLog
{
    internal static List<JsonObject> Log(RunnerFiles files) =>
        new RunnerLog(files).ReadNew().Select(l => (JsonObject)JsonNode.Parse(l)!).ToList();
}

public sealed class RunnerLogTests
{
    [Fact]
    public void Only_newline_terminated_events_are_visible_during_a_write()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var files = RunnerFiles.For(dir.FullName, "project", "dev");
            files.EnsureDirectory();
            File.WriteAllText(files.LogPath, "{}\n{\"event\":");
            Assert.Single(ScenarioLog.Log(files));
            File.AppendAllText(files.LogPath, "\"stop\"}");
            Assert.Single(ScenarioLog.Log(files));
            File.AppendAllText(files.LogPath, "\n");
            Assert.Equal("stop", (string?)ScenarioLog.Log(files)[1]["event"]);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
