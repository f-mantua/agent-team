using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Runner;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T037: the console asks before what the commands would ask or what interrupts (FR-011, R5).</summary>
public sealed class ConfirmationTests : IAsyncLifetime
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    CliHarness h = null!;
    KnownProject project = null!;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        project = new KnownProject(pid, "shop", h.Dirs.Project, "http://127.0.0.1:5199", T0);
        File.WriteAllText(AgentsFile.PathIn(h.Dirs.Project), """
            {"version":1,"agents":[
              {"name":"be-dev","role":"dev","cli":"claude"},
              {"name":"fe-dev","role":"dev","cli":"claude","permissions":"trusted","acceptRisk":true}]}
            """);
    }

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    Palette Palette() => new(h.Environment());

    [Fact]
    public void Up_and_restart_of_an_agent_with_wider_permissions_ask_with_the_changes()
    {
        var up = Palette().Confirmation(project, ["up", "fe-dev"]);
        var restart = Palette().Confirmation(project, ["restart", "fe-dev"]);

        Assert.Contains("fe-dev: first start: permissions trusted", up, StringComparison.Ordinal);
        Assert.NotNull(restart);
    }

    [Fact]
    public void Nothing_wider_or_accept_wider_or_another_agent_needs_no_question()
    {
        Assert.Null(Palette().Confirmation(project, ["up", "be-dev"]));
        Assert.Null(Palette().Confirmation(project, ["up", "fe-dev", "--accept-wider"]));
        Assert.Null(Palette().Confirmation(project, ["restart", "be-dev"]));
        Assert.Null(Palette().Confirmation(project, ["board"]));
        Assert.Null(Palette().Confirmation(project, ["stop", "be-dev"]));
    }

    [Fact]
    public void Up_with_no_name_checks_every_agent()
    {
        Assert.Contains("fe-dev", Palette().Confirmation(project, ["up"]), StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_agents_file_is_left_to_the_command_to_report()
    {
        File.Delete(AgentsFile.PathIn(h.Dirs.Project));

        Assert.Null(Palette().Confirmation(project, ["up"]));
    }

    [Fact]
    public void Stop_now_always_asks()
    {
        Assert.Contains("be-dev now", Palette().Confirmation(project, ["stop", "--now", "be-dev"]), StringComparison.Ordinal);
        Assert.Contains("all runners", Palette().Confirmation(project, ["stop", "--all", "--now"]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_runs_nothing()
    {
        string? asked = null;

        var result = await Palette().RunAsync(project, ["restart", "fe-dev"], q =>
        {
            asked = q;
            return Task.FromResult(false);
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(asked);
        Assert.False(result.Ok);
        Assert.Contains("Cancelled", result.Output, StringComparison.Ordinal);
        Assert.False(Directory.Exists(RunnerFiles.For(h.Dirs.DataDir, project.ProjectId, "fe-dev").Directory));
    }

    [Fact]
    public async Task Yes_runs_the_command()
    {
        var asked = 0;

        var result = await Palette().RunAsync(project, ["stop", "--now", "be-dev"], _ =>
        {
            asked++;
            return Task.FromResult(true);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(1, asked);
        Assert.True(result.Ok, result.Output);
        Assert.Contains("be-dev: not running", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_command_with_no_question_never_asks()
    {
        var result = await Palette().RunAsync(project, ["stop", "be-dev"], _ => throw new InvalidOperationException("asked"),
            TestContext.Current.CancellationToken);

        Assert.True(result.Ok, result.Output);
    }
}
