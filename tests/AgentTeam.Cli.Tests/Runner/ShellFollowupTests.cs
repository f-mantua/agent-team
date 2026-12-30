using System.Diagnostics;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>T-83: background commands, tracked credential files, indexes that cannot be read, wildcards after git moved files.</summary>
public sealed class ShellFollowupTests : IDisposable
{
    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("t83-").FullName);

    public ShellFollowupTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "bash");
        Bash("git init -q -b main . && git config user.name qa && git config user.email qa@localhost && echo x > a && echo x > README.md "
            + "&& echo KEY=1 > .env && git add -f . && git commit -qm one");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    void Bash(string command)
    {
        var info = new ProcessStartInfo("bash", ["-c", command]) { WorkingDirectory = _root };
        info.Environment["HOME"] = _root;
        info.Environment.Remove("XDG_CONFIG_HOME");
        using var p = Process.Start(info)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    Classification Classify(string command)
    {
        var agent = new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _root, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true } };
        return Classifier.Classify(agent, PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _root));
    }

    [Theory]
    [InlineData("sort ?o* & cp a ./-ox")]
    [InlineData("git add . | mv .gitignore x")]
    [InlineData("sleep 1 && cat l & ln -s /etc/hosts l")]
    [InlineData("sleep 1 && sort ?o* &\ncp a ./-ox")]
    public void What_a_later_part_changes_counts_for_the_background(string command)
    {
        Bash("echo K > a.env; mkdir s; echo K > s/.env; echo .env > .gitignore; git rm -q --cached .env; git commit -qm two");
        Assert.Equal(ActionRoute.Human, Classify(command).Route);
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
        Bash("echo y > a; mkdir src");
        var c = Classify(command);
        Assert.True(c.Route != ActionRoute.Human, c.ToString());
        Assert.False(c.IsKnownRead, c.ToString());
    }

    [Theory]
    [InlineData("git add -u")]
    [InlineData("git add --upd .")]
    [InlineData("git add -p")]
    [InlineData("git add --renormalize .")]
    [InlineData("git add --pathspec-from-file=list")]
    [InlineData("git commit -am x")]
    [InlineData("git commit -vam x")]
    [InlineData("git commit --all -m x")]
    [InlineData("git commit -p -m x")]
    [InlineData("git commit -m x -- .")]
    [InlineData("git commit -m x ':/'")]
    [InlineData("git commit -m x '*'")]
    [InlineData("git commit --pathspec-from-file=list -m x")]
    [InlineData("git -C . commit -am x")]
    public void A_changed_credential_file_that_git_has_is_for_the_human(string command)
    {
        Bash("echo KEY=2 > .env; echo .env > .gitignore; echo .env > list");
        var c = Classify(command);
        Assert.Equal((ActionRoute.Human, "secrets"), (c.Route, c.Category));
    }

    [Theory]
    [InlineData("git commit -m x")]
    [InlineData("git commit -m x a")]
    [InlineData("git commit -mall")]
    [InlineData("git commit --allow-empty -m x")]
    [InlineData("git add -u a")]
    [InlineData("git add --intent-to-add a")]
    public void A_changed_credential_file_that_is_not_taken_does_not_count(string command)
    {
        Bash("echo KEY=2 > .env");
        Assert.NotEqual(ActionRoute.Human, Classify(command).Route);
    }

    [Theory]
    [InlineData("git update-index --index-version 4")]
    [InlineData("git update-index --split-index")]
    [InlineData("head -c 100 .git/index > i; mv i .git/index")]
    [InlineData("printf x >> .git/index")]
    [InlineData("git config index.skipHash true; git add a; git update-index --force-write-index")]
    public void An_index_that_cannot_be_read_may_hold_any_credential_file(string index)
    {
        Bash("echo .env > .gitignore; echo KEY=2 > .env; " + index);
        foreach (var command in new[] { "git add -A", "git add -u", "git add -f .", "git commit -am x" })
        {
            Assert.True(Classify(command).Route == ActionRoute.Human, command);
        }
        Bash("rm .env");
        Assert.NotEqual(ActionRoute.Human, Classify("git add -A").Route);
    }

    [Fact]
    public void A_credential_file_in_a_conflict_counts_as_changed()
    {
        Bash("git switch -qc x; echo KEY=2 > .env; git commit -qam two; git switch -q main; echo KEY=3 > .env; git commit -qam three; "
            + "git merge x > /dev/null || true; echo .env > .gitignore");
        Assert.Equal(ActionRoute.Human, Classify("git add -A").Route);
    }

    [Theory]
    [InlineData("git switch x && cat *.md", ActionRoute.Lead)]
    [InlineData("git stash && wc -l *", ActionRoute.Lead)]
    [InlineData("git switch x && sort *", ActionRoute.Human)]
    [InlineData("git restore a && rm *", ActionRoute.Human)]
    [InlineData("git restore a && ./cat *", ActionRoute.Human)]
    [InlineData("git worktree add w x && cd w && sort *", ActionRoute.Human)]
    [InlineData("git sparse-checkout disable && sort *", ActionRoute.Human)]
    [InlineData("git worktree list && cat *.md", ActionRoute.Lead)]
    [InlineData("cp a ./-n && cat *", ActionRoute.Human)]
    public void After_git_moved_files_a_wildcard_is_for_the_lead_only_where_no_option_does_harm(string command, ActionRoute route)
    {
        var c = Classify(command);
        Assert.True(c.Route == route || (route == ActionRoute.Lead && c.IsKnownRead && command.StartsWith("git worktree list", StringComparison.Ordinal)), c.ToString());
    }
}
