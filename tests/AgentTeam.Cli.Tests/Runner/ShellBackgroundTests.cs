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

    [Theory]
    [InlineData("sleep 0.3 && sort ?o* &\necho z > ./-oTEAM.md\nwait")]
    [InlineData("sleep 0.3 && sort ?o* & # later\n\necho z > ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 && sort ?o* & sleep 0 & echo z > ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 && timeout 5 sort ?o* & echo z > ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 && sort ?o* |& cat & echo z > ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 |& sort ?o* & echo z > ./-oTEAM.md; wait")]
    [InlineData("bash -c 'sleep 0.3; sort ?o*' & echo z > ./-oTEAM.md; wait")]
    [InlineData("echo z > ./-oTEAM.md; bash -c 'sort ?o*'")]
    [InlineData("echo z > ./-oTEAM.md && sh -c \"sort ?o*\"")]
    [InlineData("bash -c 'echo z > ./-oTEAM.md'; sort ?o*")]
    [InlineData("bash -c 'sleep 0.3 && sort ?o* &' ; echo z > ./-oTEAM.md; sleep 0.6")]
    [InlineData("sleep 0.3 && sort ?o* & cp a ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 && sort ?o* & mv a ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 && sort ?o* & git mv a ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 && sort ?o* & touch ./-oTEAM.md; wait")]
    [InlineData("sleep 0.3 && cd src && sort ?o* & echo z > src/-o..; wait")]
    [InlineData("cd src & sort ?o* ; echo z > ./-oTEAM.md; sort ?o*")]
    [InlineData("sleep 0.3 && sort ?o* & git checkout -q odd -- . ; wait")]
    [InlineData("git worktree add -q ../work/w odd && cd w && sort ?o*")]
    [InlineData("git read-tree odd && git checkout-index -af && sort ?o*")]
    [InlineData("git checkout -q odd -- . && rm ?o*")]
    [InlineData("git checkout -q odd -- . && command sort ?o*")]
    [InlineData("git checkout -q odd -- . && cat a | sort ?o*")]
    [InlineData("git checkout -q odd -- . && ./cat ?o*")]
    public void A_name_like_an_option_from_another_part_or_from_git_is_for_the_human(string command)
    {
        Script("git switch -qc odd && echo z > ./-oTEAM.md && printf '#!/bin/sh\\nsort \"$@\"\\n' > cat && chmod +x cat && git add . && git commit -qm odd && git switch -q main");
        AssertHumanOrHarmless(command, c => Script(c));
    }

    [Theory]
    [InlineData("sleep 0.3 && git add . && git diff --cached &\nrm .gitignore\nwait")]
    [InlineData("sleep 0.3 && git add . && git diff --cached & echo x > .gitignore; wait")]
    [InlineData("sleep 0.3 && git add . && git diff --cached & git rm -q -f .gitignore; wait")]
    [InlineData("sleep 0.3 && git add . && git diff --cached & sed -i d .gitignore; wait")]
    [InlineData("bash -c 'sleep 0.3; git add .; git diff --cached' & rm .gitignore; wait")]
    [InlineData("rm .gitignore; bash -c 'git add .; git diff --cached'")]
    [InlineData("sleep 0.3 && cat l & ln -s .env l; wait")]
    [InlineData("ln -s .env l; bash -c 'cat l'")]
    [InlineData("sleep 0.3 && cat l & git mv src/l l; wait")]
    public void What_another_part_changes_does_not_show_a_secret(string command)
    {
        Script("echo .env > .gitignore && ln -s ../.env src/l && git add . && git commit -qm two; echo KEY=TOPSECRET > .env");
        AssertHumanOrHarmless(command, c => Script(c));
    }
}
