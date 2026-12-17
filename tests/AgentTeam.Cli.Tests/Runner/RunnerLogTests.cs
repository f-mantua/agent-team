using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>T-17 step 1: reading a runner's log.jsonl (rotation, turn slicing, tail), was LogsCommand.</summary>
public class RunnerLogTests
{
    private const string ProjectId = "01M98EF09BVNVH3W61E2EAB0RK";

    private static string Start(int turn) => $$"""{"ts":"2026-12-11T20:00:00Z","kind":"runner","event":"turn_start","turn":{{turn}}}""";

    private static string Cli(int turn) => $$"""{"ts":"2026-12-11T20:00:01Z","kind":"cli","turn":{{turn}},"line":"out {{turn}}"}""";

    [Fact]
    public void Last_turns_start_at_the_nth_last_turn_start()
    {
        string[] lines = ["{\"kind\":\"runner\",\"event\":\"started\"}", Start(1), Cli(1), Start(2), Cli(2), Start(3), Cli(3)];

        Assert.Equal([Start(3), Cli(3)], RunnerLog.LastTurns(lines, 1));
        Assert.Equal([Start(2), Cli(2), Start(3), Cli(3)], RunnerLog.LastTurns(lines, 2));
        Assert.Equal(lines[1..], RunnerLog.LastTurns(lines, 10));
    }

    [Fact]
    public void Without_a_turn_every_line_is_kept_and_bad_json_is_ignored_for_slicing()
    {
        string[] lines = ["not json", "{\"kind\":\"runner\",\"event\":\"started\"}"];

        Assert.Equal(lines, RunnerLog.LastTurns(lines, 1));
        Assert.Null(RunnerLog.Parse("not json"));
        Assert.Null(RunnerLog.Parse("[1]"));
        Assert.Equal("started", (string?)RunnerLog.Parse(lines[1])!["event"]);
    }

    [Fact]
    public void Read_last_turns_reads_the_rotated_file_then_the_current_one()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        files.EnsureDirectory();
        File.WriteAllText(files.RotatedLogPath, Start(1) + "\n" + Cli(1) + "\n");
        File.WriteAllText(files.LogPath, Start(2) + "\r\n" + Cli(2) + "\n");

        var log = new RunnerLog(files);

        Assert.Equal([Start(1), Cli(1), Start(2), Cli(2)], log.ReadLastTurns(2));
    }

    [Fact]
    public void Read_new_returns_complete_lines_once_and_starts_over_after_a_rotation()
    {
        using var dirs = new TempDirs();
        var files = RunnerFiles.For(dirs.DataDir, ProjectId, "be-dev");
        var log = new RunnerLog(files);
        Assert.Empty(log.ReadNew());

        files.EnsureDirectory();
        File.WriteAllText(files.LogPath, Start(1) + "\n" + "{\"partial");
        Assert.Equal([Start(1)], log.ReadLastTurns(1));
        Assert.Empty(log.ReadNew());

        File.AppendAllText(files.LogPath, "\":1}\n" + Cli(1) + "\n");
        Assert.Equal(["{\"partial\":1}", Cli(1)], log.ReadNew());

        File.Move(files.LogPath, files.RotatedLogPath, overwrite: true);
        File.WriteAllText(files.LogPath, Start(2) + "\n");
        Assert.Equal([Start(2)], log.ReadNew());
    }
}
