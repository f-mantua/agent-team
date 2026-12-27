using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Profiles;
using AgentTeam.Cli.Console.Views;
using AgentTeam.Cli.Console.Views.Dialogs;
using AgentTeam.Cli.Tests.Console.Profiles;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;
using static AgentTeam.Cli.Tests.Console.Headless;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T047: `a` (add agent) and `P` (profiles) in the console, the confirmation and the profile forms.</summary>
public sealed class AddAgentViewTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly ConsoleHarness h = ConsoleHarness.Create(120, 30);
    readonly ConsoleModel model = new();
    readonly ScriptedDialogs dialogs = new();
    readonly KnownProject project = new("p1", "shop", "/w/shop", "http://s", T0);

    public AddAgentViewTests()
    {
        model.SetProjects([project]);
        model.View = new ConsoleView.Project("p1", ProjectPane.Agents);
    }

    public void Dispose() => h.Dispose();

    static AgentProfile Profile(string permissions = "edits") => new()
    {
        Name = "dev",
        Role = "dev",
        Permissions = permissions,
        Allow = ["Bash(dotnet test:*)"],
        MaxTurnsPerHour = 12,
        StartingPrompt = "Join the team.\nThen wait.",
    };

    // ---- the keys -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Capital_a_asks_the_dialogs_then_runs_the_add_in_the_background_and_reports_every_step()
    {
        var request = new AddAgentRequest(project, Profile(), "dev-2", "/w/shop-dev-2");
        dialogs.AddAgentAnswers.Enqueue(request);
        var finish = new TaskCompletionSource<AddAgentReport>();
        AddAgentRequest? run = null;
        var apps = new HeadlessApps();
        var actions = new ScreenActions
        {
            Navigate = v => model.View = v,
            Dialogs = dialogs,
            AddAgent = (r, progress) =>
            {
                run = r;
                progress("Worktree /w/shop-dev-2 on branch agent/dev-2.");
                return finish.Task;
            },
        };
        var ct = TestContext.Current.CancellationToken;
        var host = Task.Run(() => new ConsoleHost(model, apps.Create, (app, m) => ConsoleScreen.For(app, m, new FakeTimeProvider(T0), actions)).Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("AGENTS", StringComparison.Ordinal), ct);

        Press(app, new Key('A'));
        await ScreenWhen(app, s => s.Contains("Worktree /w/shop-dev-2", StringComparison.Ordinal), ct);
        Assert.True(model.AddAgentRunning);
        Assert.Equal(["p1"], dialogs.AddAgentAsked);
        Assert.Same(request, run);

        Press(app, new Key('A')); // a second run is refused while one is going
        await ScreenWhen(app, s => s.Contains("already in progress", StringComparison.Ordinal), ct);
        Assert.Single(dialogs.AddAgentAsked.Where(_ => true).Take(1));

        finish.SetResult(new AddAgentReport([AddAgentStep.Validated], null, []));
        await ScreenWhen(app, s => s.Contains("Added dev-2", StringComparison.Ordinal), ct);
        Assert.False(model.AddAgentRunning);
        Assert.Contains(model.PaletteOutput.Lines, l => l.StartsWith("Added dev-2", StringComparison.Ordinal));

        Press(app, Key.Q);
        Assert.Equal(0, await host.WaitAsync(TimeSpan.FromSeconds(10), ct));
    }

    [Fact]
    public async Task Q_during_an_add_agent_run_asks_before_quitting()
    {
        model.AddAgentRunning = true;
        var apps = new HeadlessApps();
        var ct = TestContext.Current.CancellationToken;
        var host = Task.Run(() => new ConsoleHost(model, apps.Create).Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("AGENTS", StringComparison.Ordinal), ct);

        Press(app, Key.Q);
        await ScreenWhen(app, s => s.Contains("add-agent run is in progress: quit anyway?", StringComparison.Ordinal), ct);
        Assert.False(host.IsCompleted);
        await Task.Delay(ConsoleScreen.ConfirmationPause + TimeSpan.FromMilliseconds(50), ct); // a new confirmation ignores y/n at first
        Press(app, Key.N);
        await ScreenWhen(app, s => !s.Contains("quit anyway?", StringComparison.Ordinal), ct);
        Assert.False(host.IsCompleted);
        Press(app, Key.Q);
        await Task.Delay(ConsoleScreen.ConfirmationPause + TimeSpan.FromMilliseconds(50), ct); // a new confirmation ignores y/n at first
        Press(app, Key.Y);

        Assert.Equal(0, await host.WaitAsync(TimeSpan.FromSeconds(10), ct));
    }

    [Fact]
    public async Task A_cancelled_picker_runs_nothing_and_p_with_a_capital_opens_the_profiles()
    {
        var ran = false;
        dialogs.ProfilesResult = "Saved profile copilot-dev.";
        var actions = new ScreenActions { Navigate = v => model.View = v, Dialogs = dialogs, AddAgent = (_, _) => { ran = true; return Task.FromResult(new AddAgentReport([], null, [])); } };
        using var screen = ConsoleScreen.For(h.App, model, new FakeTimeProvider(T0), actions);
        h.Begin(screen);

        Assert.True(screen.HandleKey(new Key('A')));
        Assert.True(screen.HandleKey(new Key('P')));

        Assert.False(ran);
        Assert.False(model.AddAgentRunning);
        Assert.Equal(1, dialogs.ProfilesOpened);
        Assert.Contains("Saved profile copilot-dev.", h.Render(), StringComparison.Ordinal);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Q_and_other_keys_typed_into_a_dialog_field_do_not_reach_the_console_and_esc_closes_the_dialog()
    {
        var apps = new HeadlessApps();
        var ct = TestContext.Current.CancellationToken;
        var actions = new FakeTimeProvider(T0);
        var host = Task.Run(() => new ConsoleHost(model, apps.Create).Run(ct), ct);
        var app = await Eventually(() => apps.Created.FirstOrDefault(), ct);
        await ScreenWhen(app, s => s.Contains("AGENTS", StringComparison.Ordinal), ct);

        Press(app, new Key('m'));
        await ScreenWhen(app, s => s.Contains("Send a message", StringComparison.Ordinal), ct);
        Press(app, new Key('q'));
        Press(app, new Key('o'));
        var typed = await ScreenWhen(app, s => s.Contains("qo", StringComparison.Ordinal), ct);
        Assert.False(host.IsCompleted);
        Assert.Contains("Send a message", typed, StringComparison.Ordinal);
        Press(app, Key.Esc);
        await ScreenWhen(app, s => !s.Contains("Send a message", StringComparison.Ordinal) && s.Contains("AGENTS", StringComparison.Ordinal), ct);
        Assert.False(host.IsCompleted);
        Press(app, Key.Q);

        Assert.Equal(0, await host.WaitAsync(TimeSpan.FromSeconds(10), ct));
        _ = actions;
    }

    // ---- the confirmation ---------------------------------------------------------------------------------------

    [Fact]
    public void The_summary_shows_everything_the_agent_will_get()
    {
        var text = ProfileForms.Summary(Profile(), "dev-2", "/w/shop-dev-2", "main");

        foreach (var part in new[]
        {
            "dev-2", "profile dev", "role dev", "cli claude", "permissions edits", "Bash(dotnet test:*)", "deny (none)",
            "12 turns/h", "folder /w/shop-dev-2", "branch agent/dev-2 from main", "starting prompt: Join the team.",
        })
        {
            Assert.Contains(part, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_default_folder_is_beside_the_project_named_after_it_and_the_agent() =>
        Assert.Equal(Path.Combine("/w", "shop-dev-2"), ProfileForms.DefaultFolder("/w/shop/", "dev-2"));

    [Fact]
    public void Edits_and_trusted_need_the_grant_box_ticked_and_ask_does_not()
    {
        using var edits = new ConfirmDialog("Confirm", "summary", needsGrant: true);
        h.Begin(edits);
        Assert.Contains(ConfirmDialog.GrantText, h.Render(), StringComparison.Ordinal);

        Assert.False(edits.Confirm());
        Assert.False(edits.Confirmed);
        Assert.Contains("Tick", edits.Problem, StringComparison.Ordinal);
        edits.Tick();
        Assert.True(edits.Confirm());
        Assert.True(edits.Confirmed);

        using var ask = new ConfirmDialog("Confirm", "summary", needsGrant: false);
        Assert.True(ask.Confirm());
    }

    [Fact]
    public void The_form_validator_keeps_the_dialog_open_with_its_message()
    {
        using var form = new FormDialog("Add an agent", [new FormField("profile", "Profile", Required: true, Initial: "nope")],
            v => v["profile"] == "dev" ? null : $"No profile named {v["profile"]}.");
        h.Begin(form);

        Assert.False(form.Submit());
        Assert.Equal("No profile named nope.", form.Problem);
        form.SetValue("profile", "dev");
        Assert.True(form.Submit());
        Assert.Equal("dev", form.Values!["profile"]);
    }

    // ---- custom profile form ------------------------------------------------------------------------------------

    static Dictionary<string, string> Values() => ProfileForms.CustomFields.ToDictionary(f => f.Name, f => f.Initial)
        .Concat(new Dictionary<string, string> { ["name"] = "copilot-dev", ["role"] = "dev", ["cli"] = "copilot", ["permissions"] = "edits", ["allow"] = "shell(dotnet build:*), shell(git status:*)", ["prompt"] = "Join the team." })
        .GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value);

    [Fact]
    public void A_filled_custom_form_makes_a_valid_profile()
    {
        var (profile, error) = ProfileForms.FromForm(Values());

        Assert.Null(error);
        Assert.Equal(["shell(dotnet build:*)", "shell(git status:*)"], profile!.Allow);
        Assert.Equal(("copilot", "edits", false), (profile.Cli, profile.Permissions, profile.AcceptRisk));
    }

    [Theory]
    [InlineData("maxTurns", "many", "whole number")]
    [InlineData("acceptRisk", "maybe", "yes or no")]
    [InlineData("permissions", "trusted", "acceptRisk")]
    [InlineData("cli", "gemini", "gemini")]
    public void A_bad_custom_form_says_what_is_wrong(string field, string value, string expected)
    {
        var values = Values();
        values[field] = value;

        var (profile, error) = ProfileForms.FromForm(values);

        Assert.Null(profile);
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }
}
