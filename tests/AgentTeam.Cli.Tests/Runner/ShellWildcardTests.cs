using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// Bash passes the names a wildcard matches as words, so they can be options, a program or the value of an
/// option. Only classified, nothing is run (<see cref="WildcardOptionTests"/> runs them).
/// </summary>
public sealed class ShellWildcardTests : ClassifierFixture
{
    public ShellWildcardTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "names that Windows does not allow");
        Text("a.txt");
        Text("b.txt");
        Text("src/a.cs");
    }

    static readonly string[] Everyday =
    [
        "ls *", "cat *.txt", "wc -l *.txt", "grep -n x *.txt", "sort *.txt", "git diff *.txt", "cp *.txt src", "rm *.txt", "tar cf x.tar *.txt",
        "grep -r --include=*.cs x src", "head -n 5 *", "cd src && ls *", "mkdir -p out && cp *.txt out", "echo x > c.txt; sort *.txt", "dotnet build && ls *",
        "cp a.txt c.txt && cat *.txt", "mv src/a.cs src/b.cs && ls *", "find . -name *.cs", "grep TODO.* a.txt", "less *.txt", "make CI=1 && ls *", "nl -s x *.txt",
    ];

    [Fact]
    public void Ordinary_wildcards_do_not_ask_the_human() => Assert.All(Everyday, c => AssertLead(c));

    [Fact]
    public void A_file_with_the_name_of_an_option_makes_the_wildcards_that_match_it_unclear()
    {
        Text("-otest.txt");
        Text("src/--x=y");
        foreach (var command in new[]
        {
            "sort *", "sort ?otest*", "sort [-]otest*", "sort [!a]*", "sort -otest*", "ls *", "rm *.txt", "nohup sort *", "timeout 5 sort *", "ls | sort *", "sort -- *",
            "cd src && cat *", "cd src && ./x.sh *", "tar cf x.tar *", "dotnet test *",
        })
        {
            AssertUnclear(command);
        }
        AssertLead("sort ./*");
        AssertLead("sort src/*");
        AssertLead("sort a*");
        AssertLead("sort \"*\"");
        AssertLead("sort *", "Bash(sort:*)");
    }

    [Fact]
    public void The_file_may_be_made_in_the_same_line()
    {
        Text("src/deep/-x");
        foreach (var command in new[]
        {
            "echo z > ./-oa; sort *", "touch -- -oa && sort *", "touch ./-oa; sort ?oa*", "sort -o -oa a.txt; sort *", "sort a.txt -o ./-oa; sort *", "mkdir -p -- -o/a; sort */a",
            "cp a.txt ./-oa && sort *", "cp a.txt -- -oa && sort *", "tee ./-oa < a.txt; sort *", "mv src/deep/* src && cd src && sort *", "cp -r src/deep/. src && cd src && sort *", "mv src/deep/-x src && cd src && sort *",
            "git checkout x && sort *", "git stash pop; sort *",
        })
        {
            AssertUnclear(command);
        }
        AssertUnclear("touch ./-oa && sort *", "Bash(touch:*)");
        AssertLead("echo z > ./-oa; sort ./*");
        AssertLead("git checkout x && ls src/*");
    }

    [Theory]
    [InlineData("+x", "less *")]
    [InlineData("+x", "more ?x")]
    [InlineData("of=TEAM.md", "dd if=a.txt o*")]
    [InlineData("CC=x", "make C*")]
    [InlineData("CC=x", "make *")]
    [InlineData("a[1]", "test -v a*")]
    [InlineData("a[1]", "let a*")]
    public void Some_programs_read_other_names_as_more_than_a_file(string file, string command)
    {
        AssertLead("ls *");
        Text(file);
        AssertUnclear(command);
        AssertLead("ls *");
    }

    [Theory]
    [InlineData("grep -i ?.txt")]
    [InlineData("grep ?.txt a.txt")]
    [InlineData("grep -e ?.txt a.txt")]
    [InlineData("rg ?.txt a.txt")]
    [InlineData("nl -s ?.txt a.txt")]
    [InlineData("sort -t ?.txt a.txt")]
    [InlineData("head -n ?.txt")]
    [InlineData("grep -r --include ?.txt x src")]
    [InlineData("cp -t ?.txt a.txt")]
    [InlineData("printf ?.txt x")]
    [InlineData("printf -- ?.txt x")]
    [InlineData("jq ?.txt a.txt")]
    [InlineData("sed -n ?.txt a.txt")]
    [InlineData("sed -n -e ?.txt a.txt")]
    [InlineData("awk ?.txt a.txt")]
    [InlineData("git commit -m ?.txt")]
    public void A_wildcard_is_no_pattern_program_or_value(string command) => AssertUnclear(command);

    [Fact]
    public void Without_a_match_it_stays_as_it_is_written()
    {
        AssertLead("grep x?y a.txt");
        AssertLead("printf x?y");
        AssertLead("grep ?.txt a.txt", "Bash(grep:*)");
        AssertLead("nohup grep ?.txt a.txt", "Bash(grep:*)");
        AssertUnclear("echo z > xzy; grep x?y a.txt");
        AssertUnclear("echo z > xzy; printf x?y");
    }

    [Fact]
    public void The_copy_that_sed_keeps_is_checked_for_every_name_a_wildcard_matches()
    {
        Text("CLAUDE");
        var c = Classify("sed -i.md p CLAUD?");
        Assert.True(c.Route == ActionRoute.Human && c.Category == "wider-permissions", c.ToString());
        AssertLead("sed -i.bak p ?.txt");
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
