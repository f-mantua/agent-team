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

    /// <summary>A Codex command that ran: the start line and the end line.</summary>
    static void Ran(RunnerFiles files, string command, int exit, string output)
    {
        static string Item(string type, string command, int? exit, string output) => new JsonObject
        {
            ["type"] = type,
            ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = command, ["aggregated_output"] = output, ["exit_code"] = exit },
        }.ToJsonString();
        files.LogCli(1, Item("item.started", command, null, ""), stderr: false);
        files.LogCli(1, Item("item.completed", command, exit, output), stderr: false);
    }

    [Fact]
    public void A_failed_test_command_without_a_failed_count_shows_the_failure_beside_what_passed()
    {
        var claude = Files("claude");
        claude.LogCli(1, Use("Bash", "command", "pytest"), stderr: false);
        claude.LogCli(1, Result("Exit code 1\n==== 5 passed, 2 errors in 0.12s ====", error: true), stderr: false);

        Assert.Equal((ActivityKind.Tests, "✓ 5 passed  ✗ Exit code 1 ==== 5 passed, 2 errors in 0.12s ===="), Read(claude)[^1]);
    }

    [Fact]
    public void A_failed_codex_test_command_shows_its_exit_code_unless_a_failed_count_says_it()
    {
        var files = Files("codex");
        Ran(files, "pytest", 1, "5 passed, 2 errors");
        Ran(files, "pytest", 1, "1 failed, 5 passed");

        var tests = Read(files).Where(a => a.Item1 == ActivityKind.Tests).Select(a => a.Item2);

        Assert.Equal(["✓ 5 passed  ✗ exit 1: 5 passed, 2 errors", "✓ 5 passed  ✗ 1 failed"], tests);
    }

    [Theory]
    [InlineData("dotnet test --project tests/A", true)]
    [InlineData("cd web && npm run test:unit", true)]
    [InlineData("npm --prefix web test", true)]
    [InlineData("CI=1 timeout 60 npx vitest run", true)]
    [InlineData("python3 -m pytest -q", true)]
    [InlineData(".venv/bin/pytest", true)]
    [InlineData("go test ./...", true)]
    [InlineData("cargo test", true)]
    [InlineData("./gradlew test", true)]
    [InlineData("./scripts/check.sh --browser", true)]
    [InlineData("git commit -m \"add tests\"", false)]
    [InlineData("git commit -m 'fix; dotnet test runs again'", false)]
    [InlineData("ls tests", false)]
    [InlineData("cat test.log", false)]
    [InlineData("grep -rn pytest src", false)]
    [InlineData("dotnet build tests/A.Tests", false)]
    [InlineData("npm install vitest", false)]
    [InlineData("cat > a.txt <<EOF\ndon't stop\nEOF\ndotnet test", true)]
    [InlineData("dotnet \\\n  test", true)]
    [InlineData("dotnet build\nls test", false)]
    [InlineData("echo \\\"; pytest", true)]
    public void Only_a_test_runner_run_as_a_command_gives_a_test_result(string command, bool expected)
    {
        var files = Files("codex");
        Ran(files, command, 0, "109 passed");

        Assert.Equal(expected, Read(files).Any(a => a.Item1 == ActivityKind.Tests));
    }

    /// <summary>200 KB in the shapes that made the search quadratic (minutes there); generous, so a busy machine passes.</summary>
    [Theory]
    [InlineData("a=1;")]
    [InlineData("function(a){return a.b(c)};")]
    [InlineData("\\\"")]
    [InlineData("'\"")]
    [InlineData("\ndotnet -a")]
    [InlineData("timeout -a ")]
    [InlineData("\n")]
    [InlineData("a/check")]
    public void The_search_for_a_test_runner_does_not_slow_down_with_the_length(string part)
    {
        var files = Files("codex");
        Ran(files, "dotnet x " + string.Concat(Enumerable.Repeat(part, 200_000 / part.Length)) + "\ntrue", 0, "ok");
        var clock = System.Diagnostics.Stopwatch.StartNew();

        Read(files);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
    }

    [Fact]
    public void A_short_command_of_several_lines_opens_with_its_line_breaks()
    {
        var files = Files("claude");
        files.LogCli(1, Use("Bash", "command", "dotnet build\ndotnet test"), stderr: false);

        var line = Last(files);

        Assert.Equal("dotnet build\ndotnet test", line.Full());
        Assert.DoesNotContain('\n', line.Text);
    }

    // ---- the full text of a long line (T-41 round 2) --------------------------------------------------------------

    static string Long(string end) => "start\n" + string.Concat(Enumerable.Repeat("0123456789 ", 60)) + "\n" + end;

    static Activity Last(RunnerFiles files)
    {
        var log = new AgentLog(files);
        log.Poll();
        return log.Activities[^1];
    }

    [Fact]
    public void A_long_command_opens_whole_with_its_line_breaks()
    {
        var files = Files("claude");
        files.LogCli(1, Use("Bash", "command", Long("THE-END")), stderr: false);

        var line = Last(files);

        Assert.Equal(ActivityKind.Command, line.Kind);
        Assert.Equal(Long("THE-END"), line.Full());
        Assert.DoesNotContain('\n', line.Text);
    }

    [Fact]
    public void Long_words_errors_and_other_tools_open_whole()
    {
        var files = Files("claude");
        files.LogCli(1, new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = Long("SAID") }) },
        }.ToJsonString(), stderr: false);
        Assert.Equal((ActivityKind.Say, Long("SAID")), (Last(files).Kind, Last(files).Full()));

        files.LogCli(1, Result(Long("FAILED"), error: true), stderr: false);
        Assert.Equal((ActivityKind.Error, Long("FAILED")), (Last(files).Kind, Last(files).Full()));

        files.LogCli(1, Use("Agent", "prompt", new string('p', 300) + "PROMPT-END"), stderr: false);
        Assert.Contains("PROMPT-END", Last(files).Full(), StringComparison.Ordinal);

        files.LogCli(1, new string('e', 300) + "STDERR-END", stderr: true);
        Assert.Contains("STDERR-END", Last(files).Full(), StringComparison.Ordinal);

        files.LogEvent("reconnect", new JsonObject { ["error"] = new string('r', 300) + "EVENT-END" });
        Assert.Contains("EVENT-END", Last(files).Full(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_codex_command_loses_its_wrapper_and_opens_whole()
    {
        var files = Files("codex");
        Ran(files, "/bin/bash -lc '" + Long("dotnet test") + "'", 0, "7 passed");
        var log = new AgentLog(files);
        log.Poll();

        Assert.StartsWith("start", log.Activities[0].Text, StringComparison.Ordinal);
        Assert.Contains("\ndotnet test", log.Activities[0].Full(), StringComparison.Ordinal);
        Assert.Equal((ActivityKind.Tests, "✓ 7 passed"), (log.Activities[1].Kind, log.Activities[1].Text));
    }

    [Fact]
    public void The_full_text_is_escaped()
    {
        var files = Files("claude");
        files.LogCli(1, Use("Bash", "command", new string('a', 300) + (char)0x1b + "[31m"), stderr: false);

        Assert.EndsWith("\\u001b[31m", Last(files).Full(), StringComparison.Ordinal);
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
