using System.Diagnostics;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>What agents write every day must not start asking the human.</summary>
public sealed class EverydayCommandsTests : ClassifierFixture
{
    public EverydayCommandsTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
    }

    /// <summary>What agents do every day must not start asking the human: on this very repository, and quickly.</summary>
    [Theory]
    [InlineData("git add -A")]
    [InlineData("git add . && git commit -m \"x\"")]
    [InlineData("git add src tests && git diff --cached --stat")]
    [InlineData("cd src/AgentTeam.Cli && git add . && git status")]
    [InlineData("grep -rn TODO src")]
    [InlineData("cp -r docs docs2 && ls docs2")]
    [InlineData("mv README.md R.md && cat R.md")]
    [InlineData("time dotnet test --no-build")]
    [InlineData("time CI=1 dotnet build")]
    public void Everyday_commands_on_this_repository_do_not_go_to_the_human(string command)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentTeam.slnx"))) dir = dir.Parent;
        Assert.SkipWhen(dir is null, "not in the repository");
        var watch = Stopwatch.StartNew();
        var c = ClassifyIn(dir!.FullName, command);
        TestContext.Current.TestOutputHelper!.WriteLine($"{watch.ElapsedMilliseconds} ms {c}");
        Assert.True(c.Route == ActionRoute.Lead, $"{command}: {c}");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    /// <summary>What agents write every day; no file has an odd name.</summary>
    [Theory]
    // Not here (T-83): `git pull` is for the human as network, and so is a wildcard without quotes as the value of an option after
    // a build (`dotnet test --filter-class *Name`), see "Known and not covered" in delegation.md.
    [InlineData("git checkout main && cat *.md")]
    [InlineData("git stash && ls *.md")]
    [InlineData("git switch -c x && wc -l *.md")]
    [InlineData("git restore a && ls *")]
    [InlineData("mkdir -p out && find . -name *.cs")]
    [InlineData("git add a && git commit -m wip && ls *")]
    [InlineData("grep -rn --include *.cs foo src")]
    [InlineData("grep -rn foo.* src")]
    [InlineData("cp a b && diff a b; ls *")]
    public void Everyday_lines_do_not_go_to_the_human(string command)
    {
        CommitTree("src/a", "a", "TEAM.md");
        Script("git mv TEAM.md README.md && git commit -qm two");
        var c = Classify(command);
        Assert.True(c.Route != ActionRoute.Human, c.ToString());
    }

    [Theory]
    [InlineData("sleep 1 & ls *.md > out.txt")]
    [InlineData("dotnet build & dotnet test; wait")]
    [InlineData("cat *.md | sort > out.txt")]
    [InlineData("grep -rn \"foo.*\" src | tee log.txt")]
    [InlineData("git commit -am x | tail -3")]
    [InlineData("git add -u && git commit -m wip")]
    [InlineData("git add -A")]
    [InlineData("git commit --allow-empty -m always")]
    [InlineData("git commit -m x a")]
    [InlineData("git switch -c x && head -5 *.md")]
    public void Everyday_lines_stay_with_the_lead(string command)
    {
        CommitKey();
        Prepare("echo y > a; mkdir src");
        var c = Classify(command);
        Assert.True(c.Route != ActionRoute.Human, c.ToString());
        Assert.False(c.IsKnownRead, c.ToString());
    }

    /// <summary>An ordinary repository with an ignored .env, or a committed one that did not change: nothing to ask.</summary>
    [Theory]
    [InlineData("git add -A && git commit -m x")]
    [InlineData("git add -u")]
    [InlineData("git commit -am x")]
    [InlineData("git commit -m x .")]
    [InlineData("git commit -m \".\"")]
    [InlineData("git commit -F a")]
    [InlineData("git add . | cat")]
    [InlineData("dotnet build & dotnet test; wait")]
    [InlineData("git status | head -5")]
    [InlineData("cat *.txt | sort | uniq -c")]
    [InlineData("dotnet test > out.log 2>&1 & tail -n 5 *.txt")]
    [InlineData("git checkout main && cat *.txt")]
    [InlineData("git switch -c x && ls *")]
    [InlineData("git stash && wc -l *.txt | tail -1")]
    [InlineData("git log --oneline | head -3; git add -A")]
    [InlineData("sort *.txt | tee out.txt")]
    [InlineData("grep -n x *.txt | cut -d: -f1 | sort -u")]
    public void Everyday_lines_go_to_the_lead_in_several_kinds_of_repository(string command)
    {
        CommitTree("src/a", "a", "TEAM.md");
        Script("git mv TEAM.md README.md; echo x > n.txt; echo .env > .gitignore; echo K= > .env.example; git add -f .env.example .; git commit -qm two; echo KEY=1 > .env; echo y >> a");
        foreach (var kind in new[] { "true", "git update-index --untracked-cache", "git config core.fsmonitor false; git status", "git worktree add -q ../tree; cp .env ../tree" })
        {
            Script(kind);
            var c = Classify(command);
            Assert.True(c.Route != ActionRoute.Human, $"{kind}: {c}");
        }
    }
}
