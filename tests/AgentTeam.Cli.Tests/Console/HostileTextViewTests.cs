using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Contracts;
using AgentTeam.Runner;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// 006 T059 (quickstart Q11, SC-006): text from agents reaches the screen as escapes in the feed, the log, the question
/// and the project and agent names. Drawn through the real views; the escapes are what the driver would send.
/// </summary>
public sealed class HostileTextViewTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);
    const string Hostile = "\u001b]0;pwned\a \u001b[31mred\u001b[0m \u202Eevil\u200B end";

    readonly ConsoleHarness h = ConsoleHarness.Create(160, 40);
    readonly TempDirs dirs = new();
    readonly ConsoleModel model = new();

    public void Dispose()
    {
        h.Dispose();
        dirs.Dispose();
    }

    static void AssertNoRaw(string screen)
    {
        Assert.DoesNotContain('\u001b', screen);
        Assert.DoesNotContain('\a', screen);
        Assert.DoesNotContain('\u202E', screen);
        Assert.DoesNotContain('\u200B', screen);
    }

    static void AssertEscaped(string screen)
    {
        AssertNoRaw(screen);
        Assert.Contains("\\u001b", screen, StringComparison.Ordinal);
        Assert.Contains("\\u202e", screen, StringComparison.Ordinal);
        Assert.Contains("\\u200b", screen, StringComparison.Ordinal);
    }

    ConsoleScreen Show(ConsoleView view)
    {
        model.View = view;
        var time = new FakeTimeProvider(T0);
        var actions = new ScreenActions
        {
            Navigate = v => model.View = v,
            OpenLog = (pid, agent) =>
            {
                var files = RunnerFiles.For(dirs.DataDir, pid, agent, time);
                files.EnsureDirectory();
                files.LogEvent("turn_start", new JsonObject { ["turn"] = 1, ["messages"] = new JsonArray("01A") });
                files.LogEvent("cli_stdout", new JsonObject { ["line"] = Hostile });
                return new AgentLog(files);
            },
        };
        var screen = ConsoleScreen.For(h.App, model, time, actions);
        h.Begin(screen);
        return screen;
    }

    [Fact]
    public void The_feed_shows_hostile_bodies_senders_and_project_names_as_escapes()
    {
        model.SetProjects([new KnownProject("p1", "shop" + Hostile, "/w/shop", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Feed = [new MessageDto { Id = "m1", ProjectId = "p1", From = "be-dev", To = ["human"], Type = MessageType.Info, Thread = "t", Body = Hostile, CreatedAt = T0 }],
        });
        using var screen = Show(new ConsoleView.Feed("p1"));

        AssertEscaped(h.Render());
    }

    [Fact]
    public void The_project_screen_shows_hostile_messages_requests_and_names_as_escapes()
    {
        model.SetProjects([new KnownProject("p1", "shop" + Hostile, "/w/shop", "http://s", T0)]);
        model.UpdateSnapshot("p1", s => s with
        {
            State = ProjectState.Online,
            Runners = [new RunnerView("p1", "be-dev", new RunnerStatusView(null, DisplayState.Running, null))],
            Feed = [new MessageDto { Id = "m1", ProjectId = "p1", From = "evil" + Hostile, To = ["be-dev"], Type = MessageType.Info, Thread = "t", Body = Hostile, CreatedAt = T0 }],
        });
        model.SetQuestions([new PendingQuestion("p1", "be-dev", "q1", "Bash" + Hostile, Hostile, T0, T0.AddMinutes(15))]);
        using var screen = Show(new ConsoleView.Project("p1", ProjectPane.Agents));

        AssertEscaped(h.Render());
    }

    [Fact]
    public void The_log_shows_hostile_cli_output_as_escapes()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        using var screen = Show(new ConsoleView.Agent("p1", "be-dev", Raw: false));

        // Readable: the runner log text is flattened (AdapterText.OneLine) before the view; nothing raw may reach the screen.
        var readable = h.Render();
        Assert.Contains("pwned", readable, StringComparison.Ordinal);
        AssertNoRaw(readable);
        // Raw JSON lines: the JSON's own \u001B spelling, never the characters.
        screen.HandleKey(new Terminal.Gui.Input.Key('r'));
        var raw = h.Render();
        AssertNoRaw(raw);
        Assert.Contains("\\u001b", raw, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\\u202e", raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_question_shows_its_hostile_request_and_tool_as_escapes()
    {
        model.SetProjects([new KnownProject("p1", "shop", "/w/shop", "http://s", T0)]);
        model.SetQuestions([new PendingQuestion("p1", "be-dev", "q1", "Bash" + Hostile, ConsoleText.SafeOneLine(Hostile), T0, T0.AddMinutes(15))]);
        using var screen = Show(ConsoleView.Overview);

        AssertEscaped(h.Render());
    }
}
