using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Console.Views;
using Microsoft.Extensions.Time.Testing;
using Terminal.Gui.Input;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T058: capital F on the overview forgets projects whose folder is gone; credentials stay (FR-016).</summary>
public sealed class ForgetProjectTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    readonly ConsoleHarness h = ConsoleHarness.Create(120, 30);
    readonly FakeTimeProvider time = new(T0);
    readonly TempDirs dirs = new();
    readonly ConsoleModel model = new();
    readonly KnownProject gone;
    readonly KnownProject here;

    public ForgetProjectTests()
    {
        gone = new KnownProject("p-gone", "old", "/w/old", "http://s", T0);
        here = new KnownProject("p-here", "shop", "/w/shop", "http://s", T0);
        var known = new KnownProjects(dirs.DataDir);
        known.Upsert(new ProjectConfig { ProjectId = gone.ProjectId, Name = gone.Name, Server = gone.Server }, dirs.NewDir("old"));
        known.Upsert(new ProjectConfig { ProjectId = here.ProjectId, Name = here.Name, Server = here.Server }, dirs.NewDir("shop"));
        model.SetProjects([gone, here]);
        model.UpdateSnapshot("p-gone", s => s with { State = ProjectState.FolderNotFound });
        model.UpdateSnapshot("p-here", s => s with { State = ProjectState.Online });
    }

    public void Dispose()
    {
        h.Dispose();
        dirs.Dispose();
    }

    ConsoleScreen Show(CliEnvironment? env = null)
    {
        var actions = new ConsoleActions(env ?? Cli.Offline(dirs));
        var screenActions = new ScreenActions
        {
            Navigate = v => model.View = v,
            Forget = id =>
            {
                var result = actions.Forget(model.Find(id)!.Known);
                model.SetProjects(model.Projects.Where(p => p.Known.ProjectId != id).Select(p => p.Known));
                return result;
            },
        };
        var screen = ConsoleScreen.For(h.App, model, time, screenActions);
        h.Begin(screen);
        return screen;
    }

    [Fact]
    public void Capital_f_asks_then_forgets_only_the_project_whose_folder_is_gone_and_keeps_the_credentials()
    {
        new CredentialStore(dirs.DataDir).Save("p-gone", "human", "tok");
        using var screen = Show();

        Assert.True(screen.HandleKey(new Key('F')));
        Assert.Contains("Forget old (folder not found)?", h.Render(), StringComparison.Ordinal);
        time.Advance(ConsoleScreen.ConfirmationPause);
        screen.HandleKey(Key.Y);

        Assert.Equal(["p-here"], model.Projects.Select(p => p.Known.ProjectId));
        Assert.DoesNotContain(new KnownProjects(dirs.DataDir).List(), p => p.ProjectId == "p-gone");
        Assert.Equal("tok", new CredentialStore(dirs.DataDir).Get("p-gone", "human"));
        Assert.Contains("Forgot old", h.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void No_or_esc_forgets_nothing()
    {
        using var screen = Show();

        screen.HandleKey(new Key('F'));
        time.Advance(ConsoleScreen.ConfirmationPause);
        screen.HandleKey(Key.N);
        screen.HandleKey(new Key('F'));
        screen.HandleKey(Key.Esc);

        Assert.Equal(2, model.Projects.Count);
    }

    [Fact]
    public void With_no_project_in_that_state_it_says_so()
    {
        model.UpdateSnapshot("p-gone", s => s with { State = ProjectState.Online });
        using var screen = Show();

        screen.HandleKey(new Key('F'));

        Assert.Contains("No project to forget", h.Render(), StringComparison.Ordinal);
        Assert.Equal(2, model.Projects.Count);
    }
}
