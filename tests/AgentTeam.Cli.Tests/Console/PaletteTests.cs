using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T036: the palette's rules (contracts/cli.md "Palette rules", FR-009, FR-010).</summary>
public sealed class PaletteTests : IAsyncLifetime
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    CliHarness h = null!;
    KnownProject project = null!;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        project = new KnownProject(pid, "shop", h.Dirs.Project, "http://127.0.0.1:5199", T0);
    }

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    static Task<bool> No(string _) => Task.FromResult(false);

    // ---- tokenising ---------------------------------------------------------------------------------------------

    [Fact]
    public void Quotes_group_words_and_a_leading_team_is_dropped()
    {
        Assert.Equal(["task", "add", "Login form", "--assign", "dev-1"],
            Palette.SplitCommandLine("team task add \"Login form\" --assign dev-1"));
        Assert.Equal(["send", "dev-1", "it's \"ok\"", "x y"], Palette.SplitCommandLine(@"send dev-1 ""it's \""ok\"""" 'x y'"));
        Assert.Equal(["a", ""], Palette.SplitCommandLine("a \"\""));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("team")]
    public void An_empty_line_is_a_parse_error(string line) =>
        Assert.Contains("Type a team command", Assert.Throws<FormatException>(() => Palette.SplitCommandLine(line)).Message, StringComparison.Ordinal);

    [Fact]
    public void An_unbalanced_quote_is_a_parse_error() =>
        Assert.Contains("Unbalanced quote", Assert.Throws<FormatException>(() => Palette.SplitCommandLine("send dev-1 \"oops")).Message, StringComparison.Ordinal);

    // ---- rejected -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("board --project x", "--project")]
    [InlineData("board --server=http://x", "--server")]
    [InlineData("--as dev-1 inbox", "--as")]
    [InlineData("inbox --as=dev-1", "--as")]
    public void Project_server_and_as_are_rejected_with_their_hint(string line, string option)
    {
        var why = Palette.Rejection(Palette.SplitCommandLine(line));

        Assert.StartsWith($"{option} is not available in the console", why, StringComparison.Ordinal);
        Assert.Contains("switch project with `p`; commands run as human", why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("serve", "run it in a terminal of its own")]
    [InlineData("run-agent be-dev", "run it in a terminal of its own")]
    [InlineData("permit", "run it in a terminal of its own")]
    [InlineData("console", "you are in it")]
    [InlineData("attach be-dev --now", "select the agent and press Enter")]
    public void Commands_that_make_no_sense_in_the_console_are_rejected_with_their_hint(string line, string hint)
    {
        var why = Palette.Rejection(Palette.SplitCommandLine(line));

        Assert.Contains("is not available in the console", why, StringComparison.Ordinal);
        Assert.Contains(hint, why, StringComparison.Ordinal);
    }

    [Fact]
    public void A_word_in_a_message_body_is_not_a_command()
    {
        Assert.Null(Palette.Rejection(Palette.SplitCommandLine("send dev-1 serve")));
        Assert.Null(Palette.Rejection(Palette.SplitCommandLine("board --json")));
    }

    // ---- running ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_rejected_line_runs_nothing()
    {
        var result = await new Palette(h.Environment()).RunAsync(project, ["serve"], No, TestContext.Current.CancellationToken);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("not available in the console", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Commands_run_in_process_as_human_in_the_project_and_the_output_is_captured()
    {
        var result = await new Palette(h.Environment()).RunAsync(project, ["task", "add", "Login form", "--assign", "dev-1"], No,
            TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Output);
        var board = await h.RunAsync("--as", "dev-1", "board", "--json");
        Assert.Contains("Login form", board.Out, StringComparison.Ordinal);
        var shown = await new Palette(h.Environment()).RunAsync(project, ["board"], No, TestContext.Current.CancellationToken);
        Assert.Contains("Login form", shown.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_session_variables_are_dropped_and_the_projects_own_are_set()
    {
        h.Variables[CliEnvironment.AgentVariable] = "dev-1"; // a console started from an agent's shell must still act as human
        h.Variables[CliEnvironment.ProjectVariable] = "somewhere-else";
        var elsewhere = h.Dirs.NewDir("elsewhere");
        var env = h.Environment(elsewhere);

        var result = await new Palette(env).RunAsync(project, ["task", "add", "As human", "--json"], No, TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Output);
        Assert.Contains("\"createdBy\":\"human\"", result.Output.Replace(" ", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_body_that_starts_with_a_dash_goes_after_the_double_dash()
    {
        var result = await new Palette(h.Environment()).RunAsync(project, ["send", "--type", "info", "--", "dev-1", "-rf is dangerous"], No,
            TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Output);
        var inbox = await h.RunAsync("--as", "dev-1", "inbox", "--json");
        Assert.Contains("-rf is dangerous", inbox.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_command_reports_its_exit_code_and_message()
    {
        var result = await new Palette(h.Environment()).RunAsync(project, ["task", "show", "T-99"], No, TestContext.Current.CancellationToken);

        Assert.False(result.Ok);
        Assert.NotEqual("", result.Output);
        Assert.False(result.ToAction().Ok);
    }

    // ---- approvals are bound to what was shown (pr-reviewer, 006 finding 2) --------------------------------------------------

    void WriteAgents(string json)
    {
        Directory.CreateDirectory(Path.Combine(h.Dirs.Project, ".team"));
        File.WriteAllText(AgentTeam.Cli.Runner.AgentsFile.PathIn(h.Dirs.Project), json);
    }

    [Fact]
    public async Task An_approval_is_void_when_agents_json_changed_after_the_question_was_shown()
    {
        WriteAgents("""{"version":1,"agents":[{"name":"qa","role":"tester","cli":"claude","permissions":"edits"}]}""");
        var question = "";

        var result = await new Palette(h.Environment()).RunAsync(project, ["up", "qa"], q =>
        {
            question = q;
            // someone widens the agent while the question is on screen
            WriteAgents("""{"version":1,"agents":[{"name":"qa","role":"tester","cli":"claude","permissions":"trusted","acceptRisk":true}]}""");
            return Task.FromResult(true);
        }, TestContext.Current.CancellationToken);

        Assert.Contains("permissions edits", question, StringComparison.Ordinal);
        // The command itself refuses: what it loads is not what was approved (round 2: bound to the snapshot, not re-asked).
        Assert.Contains("changed since", result.Output, StringComparison.Ordinal);
        Assert.Contains("not started", result.Output, StringComparison.Ordinal);
        Assert.Null(RunnerState(AgentTeamTestRunner("qa")));
    }

    [Theory]
    [InlineData("up")]
    [InlineData("restart")]
    public async Task A_change_after_the_check_and_before_the_command_loads_agents_json_is_refused(string command)
    {
        WriteAgents("""{"version":1,"agents":[{"name":"qa","role":"tester","cli":"claude","permissions":"edits"}]}""");
        var palette = new Palette(h.Environment());
        // What the approval was given for: the question and its fingerprints, taken from one snapshot.
        var args = Palette.Approved([command, "qa"], [Fingerprint("qa")]);
        // ... then agents.json is widened before the command reads it
        WriteAgents("""{"version":1,"agents":[{"name":"qa","role":"tester","cli":"claude","permissions":"trusted","acceptRisk":true}]}""");

        var result = await palette.RunAsync(project, args, No, TestContext.Current.CancellationToken);

        Assert.Contains("changed since", result.Output, StringComparison.Ordinal);
        Assert.Contains("not started", result.Output, StringComparison.Ordinal);
    }

    /// <summary>pr-reviewer round 2: a replacement with nothing wider is still not what was approved.</summary>
    [Theory]
    [InlineData("up")]
    [InlineData("restart")]
    public async Task A_replacement_that_needs_no_question_is_refused_too(string command)
    {
        WriteAgents("""{"version":1,"agents":[{"name":"qa","role":"tester","cli":"claude","permissions":"edits"}]}""");
        var args = Palette.Approved([command, "qa"], [Fingerprint("qa")]);
        WriteAgents("""{"version":1,"agents":[{"name":"qa","role":"reviewer","cli":"claude","permissions":"ask"}]}""");

        var result = await new Palette(h.Environment()).RunAsync(project, args, No, TestContext.Current.CancellationToken);

        Assert.Contains("changed since", result.Output, StringComparison.Ordinal);
        Assert.Contains("not started", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("not on PATH", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Approved_adds_one_approved_option_per_fingerprint_and_nothing_else()
    {
        Assert.Equal(["up", "qa", "--approved", "aa", "--approved", "bb"], Palette.Approved(["up", "qa"], ["aa", "bb"]));
        Assert.Equal(["stop", "--now"], Palette.Approved(["stop", "--now"], []));
    }

    string Fingerprint(string name)
    {
        var agent = AgentTeam.Cli.Runner.AgentsFile.Load(h.Dirs.Project).Single(a => a.Name == name);
        return AgentTeam.Cli.Runner.WiderPermissions.Fingerprint(agent, AgentTeam.Cli.Runner.WiderPermissions.FirstStart(h.Dirs.Project, agent));
    }

    AgentTeam.Runner.RunnerFiles AgentTeamTestRunner(string name) =>
        AgentTeam.Runner.RunnerFiles.For(h.Environment().DataDirectory, project.ProjectId, name, TimeProvider.System);

    static AgentTeam.Runner.RunnerState? RunnerState(AgentTeam.Runner.RunnerFiles files) => files.ReadState();

    [Fact]
    public async Task Two_wider_agents_are_approved_once_for_what_was_shown_and_started()
    {
        WriteAgents("""{"version":1,"agents":[{"name":"qa","role":"tester","cli":"claude","permissions":"edits"},{"name":"qb","role":"tester","cli":"claude","permissions":"edits"}]}""");
        var questions = new List<string>();

        // No claude on PATH: the command fails after the approval, which is all this test needs to see.
        var result = await new Palette(h.Environment()).RunAsync(project, ["up"], q =>
        {
            questions.Add(q);
            return Task.FromResult(true);
        }, TestContext.Current.CancellationToken);

        var shown = Assert.Single(questions);
        Assert.Contains("qa", shown, StringComparison.Ordinal);
        Assert.Contains("qb", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("end of input", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not confirmed", result.Output, StringComparison.OrdinalIgnoreCase);
    }

    // ---- history ------------------------------------------------------------------------------------------------

    [Fact]
    public void The_history_keeps_the_newest_100_without_duplicates_and_trims()
    {
        var history = new PaletteHistory();
        for (var i = 0; i < 120; i++)
        {
            history.Add($"board {i}");
        }
        history.Add("  board 119 ");
        history.Add("   ");

        Assert.Equal(PaletteHistory.Limit, history.Items.Count);
        Assert.Equal("board 20", history.Items[0]);
        Assert.Equal("board 119", history.Items[^1]);
    }

    [Fact]
    public void The_output_keeps_the_newest_lines_and_escapes_them()
    {
        var output = new PaletteOutput();
        output.Add("a\u001b[31mred");
        for (var i = 0; i < PaletteOutput.Limit + 5; i++)
        {
            output.Add("line " + i);
        }

        Assert.Equal(PaletteOutput.Limit, output.Lines.Count);
        Assert.Equal("line " + (PaletteOutput.Limit + 4), output.Lines[^1]);
        Assert.DoesNotContain(output.Lines, l => l.Contains('\u001b', StringComparison.Ordinal));
    }
}
