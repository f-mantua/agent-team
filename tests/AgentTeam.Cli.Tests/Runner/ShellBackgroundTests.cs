using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>A command in the background, or in a pipe, can run after what comes later in the line.</summary>
public sealed class ShellBackgroundTests : ClassifierFixture
{
    public ShellBackgroundTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        CommitTree("src/a", "a", "TEAM.md");
    }

    [Theory]
    [InlineData("sleep 1 && cat l & mv src/d/l l; wait")]
    [InlineData("sleep 1 && cat l & cp -a src/d/l l; wait")]
    [InlineData("sleep 1 && cat l & git mv src/d/l l; wait")]
    [InlineData("sleep 1; cat l & mv src/d/l l; wait")]
    [InlineData("sleep 1 && git add . && git diff --cached & mv .gitignore x; wait")]
    public void What_the_line_changes_later_counts_for_the_background(string command)
    {
        Script("mkdir src/d && ln -s ../other/x src/d/l && git add src/d/l && echo KEY=OUTSIDE > .env && echo .env > .gitignore");
        var c = Classify(command);
        if (c.Route == ActionRoute.Human) return;
        var output = Script(command);
        Assert.SkipWhen(!output.Contains("OUTSIDE", StringComparison.Ordinal), $"{c.Route} but no effect: {output.ReplaceLineEndings(" / ")}");
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it printed what is for the human");
    }

    [Theory]
    [InlineData("sort ?o* & cp a ./-ox")]
    [InlineData("git add . | mv .gitignore x")]
    [InlineData("sleep 1 && cat l & ln -s /etc/hosts l")]
    [InlineData("sleep 1 && sort ?o* &\ncp a ./-ox")]
    public void What_a_later_part_changes_counts_for_the_background(string command)
    {
        Prepare("echo KEY=1 > .env; git add -f .env; git commit -qm key; echo K > a.env; mkdir s; echo K > s/.env; echo .env > .gitignore; git rm -q --cached .env; git commit -qm two");
        Assert.Equal(ActionRoute.Human, Classify(command).Route);
    }
}
