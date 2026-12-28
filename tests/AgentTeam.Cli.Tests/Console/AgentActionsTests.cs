using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Profiles;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Cli.Console.Views.Dialogs;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>A dialogs double: forms answer from a queue (null = cancelled), palettes are only counted.</summary>
public sealed class ScriptedDialogs : IConsoleDialogs
{
    public Queue<IReadOnlyDictionary<string, string>?> Answers { get; } = new();
    public List<(string Title, IReadOnlyList<FormField> Fields)> Asked { get; } = [];
    public List<string> Palettes { get; } = [];

    public IReadOnlyDictionary<string, string>? Ask(string title, IReadOnlyList<FormField> fields)
    {
        Asked.Add((title, fields));
        return Answers.Count > 0 ? Answers.Dequeue() : null;
    }

    public void Palette(string projectId) => Palettes.Add(projectId);

    public List<(string Title, string Text)> Shown { get; } = [];

    /// <summary>What happens while a text or a request is open.</summary>
    public Action? WhileOpen { get; set; }

    public void ShowText(string title, string text)
    {
        Shown.Add((title, text));
        WhileOpen?.Invoke();
    }

    /// <summary>What is typed in the request dialog: yes, no, or null (closed), also when the queue is empty.</summary>
    public Queue<bool?> RequestAnswers { get; } = new();

    public bool? ShowRequest(string title, string request)
    {
        Shown.Add((title, request));
        WhileOpen?.Invoke();
        return RequestAnswers.Count > 0 ? RequestAnswers.Dequeue() : null;
    }

    public Queue<AddAgentRequest?> AddAgentAnswers { get; } = new();
    public List<string> AddAgentAsked { get; } = [];

    public AddAgentRequest? AskAddAgent(KnownProject project)
    {
        AddAgentAsked.Add(project.ProjectId);
        return AddAgentAnswers.Count > 0 ? AddAgentAnswers.Dequeue() : null;
    }

    public string? ProfilesResult { get; set; }
    public int ProfilesOpened { get; private set; }

    public string? ManageProfiles()
    {
        ProfilesOpened++;
        return ProfilesResult;
    }
}

/// <summary>006 T038: the action keys run the same commands as the palette would, and show the result.</summary>
public sealed class AgentActionsTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly ConsoleHarness h = ConsoleHarness.Create(120, 30);
    readonly FakeTimeProvider time = new(T0);
    readonly ConsoleModel model = new();
    readonly ScriptedDialogs dialogs = new();
    readonly List<string> ran = [];
    PaletteResult next = new(0, "fe-dev: started");

    public AgentActionsTests()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [Row("be-dev"), Row("fe-dev")],
        });
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
    }

    public void Dispose() => h.Dispose();

    static RunnerView Row(string agent) => new("p1", agent, new RunnerStatusView(null, DisplayState.Stopped, null));

    ConsoleScreen Show()
    {
        var actions = new ScreenActions
        {
            Navigate = v => model.View = v,
            Dialogs = dialogs,
            Run = (pid, args, _, _) =>
            {
                ran.Add(pid + ": " + string.Join(' ', args));
                return Task.FromResult(next);
            },
        };
        var screen = ConsoleScreen.For(h.App, model, time, actions);
        h.Begin(screen);
        return screen;
    }

    [Fact]
    public void S_x_X_and_R_run_up_stop_stop_now_and_restart_on_the_selected_agent()
    {
        using var screen = Show();
        screen.HandleKey(Key.CursorDown); // fe-dev

        foreach (var key in "sxXR")
        {
            Assert.True(screen.HandleKey(new Key(key)));
        }

        Assert.Equal(["p1: up fe-dev", "p1: stop fe-dev", "p1: stop --now fe-dev", "p1: restart fe-dev"], ran);
    }

    [Fact]
    public void The_result_shows_in_the_status_line_for_5_seconds_and_stays_in_the_palette_output()
    {
        using var screen = Show();

        screen.HandleKey(new Key('s'));

        Assert.Contains("fe-dev: started", h.Render().Replace("be-dev", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("fe-dev: started", h.Render(), StringComparison.Ordinal);
        time.Advance(ConsoleScreen.StatusDuration + TimeSpan.FromSeconds(1));
        screen.Refresh();
        Assert.DoesNotContain("started", h.Render(), StringComparison.Ordinal);
        Assert.Contains("fe-dev: started", model.PaletteOutput.Lines);
    }

    [Fact]
    public void A_failed_command_shows_its_error()
    {
        next = new PaletteResult(1, "be-dev: cannot start");
        using var screen = Show();

        screen.HandleKey(new Key('s'));

        Assert.Contains("be-dev: cannot start", h.Render(), StringComparison.Ordinal);
        Assert.Contains("be-dev: cannot start", model.PaletteOutput.Lines);
    }

    [Fact]
    public void M_asks_for_to_and_body_and_sends_a_message_to_the_selected_agent()
    {
        dialogs.Answers.Enqueue(new Dictionary<string, string> { ["to"] = "be-dev", ["body"] = "hello there" });
        using var screen = Show();

        screen.HandleKey(new Key('m'));

        var (title, fields) = Assert.Single(dialogs.Asked);
        Assert.Equal("Send a message", title);
        Assert.Equal("be-dev", fields.First(f => f.Name == "to").Initial);
        Assert.All(fields, f => Assert.True(f.Required));
        Assert.Equal(["p1: send --type info -- be-dev hello there"], ran);
    }

    [Fact]
    public void D_sends_a_directive_and_a_cancelled_form_runs_nothing()
    {
        dialogs.Answers.Enqueue(new Dictionary<string, string> { ["to"] = "@all", ["body"] = "stop" });
        dialogs.Answers.Enqueue(null);
        using var screen = Show();

        screen.HandleKey(new Key('d'));
        screen.HandleKey(new Key('d'));

        Assert.Equal(["p1: send --type directive -- @all stop"], ran);
    }

    [Fact]
    public void T_adds_a_task_with_the_optional_assignee_and_team()
    {
        dialogs.Answers.Enqueue(new Dictionary<string, string> { ["title"] = "Login form", ["assignee"] = "fe-dev", ["team"] = "" });
        dialogs.Answers.Enqueue(new Dictionary<string, string> { ["title"] = "-odd", ["assignee"] = "", ["team"] = "web" });
        using var screen = Show();

        screen.HandleKey(new Key('t'));
        screen.HandleKey(new Key('t'));

        Assert.Equal(["p1: task add --assign fe-dev -- Login form", "p1: task add --team web -- -odd"], ran);
        Assert.Equal(new[] { "title", "assignee", "team" }, dialogs.Asked[0].Fields.Select(f => f.Name));
        Assert.True(dialogs.Asked[0].Fields[0].Required);
    }

    [Fact]
    public void The_agent_keys_do_nothing_on_the_overview_and_the_colon_opens_the_palette_for_a_project()
    {
        model.View = ConsoleView.Overview;
        using var screen = Show();

        Assert.False(screen.HandleKey(new Key('s')));
        Assert.False(screen.HandleKey(new Key('t')));
        Assert.True(screen.HandleKey(new Key(':')));

        Assert.Empty(ran);
        Assert.Equal(["p1"], dialogs.Palettes);
    }

    [Fact]
    public void The_agent_view_acts_on_its_own_agent()
    {
        model.View = new ConsoleView.Agent("p1", "be-dev", Raw: false);
        using var screen = Show();

        screen.HandleKey(new Key('R'));

        Assert.Equal(["p1: restart be-dev"], ran);
    }

    [Fact]
    public void Keys_are_ignored_while_the_attach_style_question_is_open()
    {
        using var screen = Show();
        string? answered = null;
        screen.Ask("Really?", a => answered = a?.ToString());

        screen.HandleKey(new Key('s'));
        time.Advance(ConsoleScreen.ConfirmationPause);
        screen.HandleKey(new Key('y'));

        Assert.Empty(ran);
        Assert.Equal("True", answered);
    }
}
