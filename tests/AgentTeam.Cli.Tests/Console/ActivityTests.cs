using System.Text.Json.Nodes;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>T-41: the runner log and the messages as the activity lines of the project screen.</summary>
public sealed class ActivityTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 27, 20, 0, 0, TimeSpan.Zero);

    readonly TempDirs dirs = new();
    readonly FakeTimeProvider time = new(T0);

    public void Dispose() => dirs.Dispose();

    RunnerFiles Files(string cli)
    {
        var files = RunnerFiles.For(dirs.DataDir, "p1", "be-dev", time);
        files.EnsureDirectory();
        files.WriteAgent(new RunnerAgent("p1", "http://s", new AgentSpec { Name = "be-dev", Role = "dev", Cli = cli, Workdir = "/w" }));
        return files;
    }

    static List<(ActivityKind, string)> Read(RunnerFiles files)
    {
        var log = new AgentLog(files);
        log.Poll();
        return [.. log.Activities.Select(a => (a.Kind, a.Text))];
    }

    static string Use(string tool, string argument, string value) => new JsonObject
    {
        ["type"] = "assistant",
        ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["name"] = tool, ["input"] = new JsonObject { [argument] = value } }) },
    }.ToJsonString();

    /// <summary>As claude writes it: the output twice, in the result and in tool_use_result.</summary>
    static string Result(string output, bool error = false) => new JsonObject
    {
        ["type"] = "user",
        ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["content"] = output, ["is_error"] = error }) },
        ["tool_use_result"] = new JsonObject { ["stdout"] = output },
    }.ToJsonString();

    [Theory]
    [InlineData("Test run summary: Failed!\n  total: 111\n  failed: 1\n  succeeded: 109\n  skipped: 1", "109 passed  ✗ 1 failed")]
    [InlineData("Passed!  - Failed:     0, Passed:   109, Skipped:     0, Total:   109, Duration: 5 s - A.dll (net11.0)", "109 passed")]
    [InlineData("Failed!  - Failed:     2, Passed:     3, Skipped:     0, Total:     5 - A.dll\nPassed!  - Failed:     0, Passed:     7, Skipped:     0, Total:     7 - B.dll", "10 passed  ✗ 2 failed")]
    [InlineData("==== 1 failed, 12 passed in 0.12s ====", "12 passed  ✗ 1 failed")]
    public void The_output_of_a_test_command_shows_as_passed_and_failed(string output, string expected)
    {
        var files = Files("claude");
        files.LogCli(1, Use("Bash", "command", "dotnet test"), stderr: false);
        files.LogCli(1, Result(output), stderr: false);

        Assert.Equal([(ActivityKind.Command, "dotnet test"), (ActivityKind.Tests, "✓ " + expected)], Read(files));
    }

    [Fact]
    public void Text_about_tests_in_the_output_of_another_command_is_not_a_test_result()
    {
        var files = Files("claude");
        files.LogCli(1, Use("Bash", "command", "cat notes.md"), stderr: false);
        files.LogCli(1, Result("109 passed"), stderr: false);

        Assert.Equal([(ActivityKind.Command, "cat notes.md")], Read(files));
    }

    [Fact]
    public void Claude_edits_words_and_errors_have_their_own_lines()
    {
        var files = Files("claude");
        files.LogCli(1, Use("Write", "file_path", "/w/src/a_b.cs"), stderr: false);
        files.LogCli(1, Result("ok"), stderr: false);
        files.LogCli(1, Use("Bash", "command", "rm x"), stderr: false);
        files.LogCli(1, Result("denied by human", error: true), stderr: false);

        Assert.Equal([(ActivityKind.Edit, "a_b.cs"), (ActivityKind.Command, "rm x"), (ActivityKind.Error, "denied by human")], Read(files));
    }

    [Fact]
    public void Codex_commands_lose_their_shell_wrapper_and_show_only_failures()
    {
        var files = Files("codex");
        static string Item(string type, string command, int? exit, string output) => new JsonObject
        {
            ["type"] = type,
            ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = command, ["aggregated_output"] = output, ["exit_code"] = exit },
        }.ToJsonString();
        files.LogCli(1, Item("item.started", "/bin/bash -lc 'echo hi'", null, ""), stderr: false);
        files.LogCli(1, Item("item.completed", "/bin/bash -lc 'echo hi'", 0, "hi\n"), stderr: false);
        files.LogCli(1, Item("item.started", "ls nope", null, ""), stderr: false);
        files.LogCli(1, Item("item.completed", "ls nope", 2, "no such file\n"), stderr: false);

        Assert.Equal([(ActivityKind.Command, "echo hi"), (ActivityKind.Command, "ls nope"), (ActivityKind.Error, "exit 2: no such file")], Read(files));
    }

    [Fact]
    public void Runner_events_show_permission_outcomes_and_skip_the_noise()
    {
        var files = Files("claude");
        files.LogEvent("messages", new JsonObject { ["ids"] = new JsonArray("01A") });
        files.LogEvent("turn_start", new JsonObject { ["turn"] = 1, ["messages"] = new JsonArray("01A") });
        files.LogEvent("permission", new JsonObject { ["questionId"] = "q1", ["verdict"] = "allow", ["by"] = "human" });
        files.LogEvent("permission", new JsonObject { ["questionId"] = "q2", ["verdict"] = "deny", ["by"] = "timeout" });
        files.LogEvent("waiting");

        Assert.Equal([(ActivityKind.Event, "turn 1 started (1 message)"), (ActivityKind.Permission, "permission allowed (human)"),
            (ActivityKind.Permission, "permission denied (timeout)")], Read(files));
    }

    [Fact]
    public void Messages_to_the_agent_and_its_permission_questions_join_the_log_in_time_order()
    {
        var files = Files("claude");
        time.Advance(TimeSpan.FromMinutes(2));
        files.LogCli(1, Use("Bash", "command", "ls"), stderr: false);
        var log = new AgentLog(files);
        log.Poll();
        MessageDto Message(string id, string from, IReadOnlyList<string> to, int minute, MessageType type = MessageType.Info) => new()
        {
            Id = id, ProjectId = "p1", From = from, To = to, Type = type, Thread = "t", Body = "body " + id, CreatedAt = T0.AddMinutes(minute),
            ExpiresAt = type == MessageType.Question ? T0.AddHours(1) : null,
        };
        MessageDto[] feed =
        [
            Message("1", "architect@default", ["be-dev@default"], 1),
            Message("2", "human", ["@default"], 3) with { Recipients = ["be-dev@default", "fe-dev@default"] },
            Message("3", "be-dev@default", ["architect"], 3),
            Message("4", "be-dev@default", ["human"], 4, MessageType.Question),
            Message("5", "architect", ["fe-dev"], 5),
            Message("6", "lead@web", ["be-dev"], 6),
        ];
        PendingQuestion[] pending =
        [
            new("p1", "be-dev", "4", "Bash", "body 4", T0.AddMinutes(4), T0.AddHours(1)),
            new("p1", "be-dev", "7", "Edit", null, T0.AddMinutes(7), T0.AddHours(1)),
            new("p1", "fe-dev", "8", "Edit", "no", T0.AddMinutes(8), T0.AddHours(1)),
        ];

        var lines = AgentActivity.For("be-dev", log.Activities, feed, pending);

        Assert.Equal(["architect: body 1", "ls", "human: body 2", "permission: body 4", "lead@web: body 6", "permission: Edit"], lines.Select(l => l.Text));
        Assert.Equal([true, false, true, true, true, true], lines.Select(l => l.Opens));
    }
}
