using System.Text;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Other forms of the lines in <see cref="ShellBypassTests"/>, and every reader with every short option.</summary>
public sealed class ShellBypassRelativesTests : ClassifierFixture
{
    const string Secret = "printf 'KEY=TOPSECRET\\n' > .env";
    const string LinkToSecret = "mkdir src/d src/e && ln -s ../../.env src/d/l";
    const string LinkOut = "mkdir src/d && ln -s ../other/x src/d/l";
    const string Tool = "mkdir src/bin && printf '#!/bin/sh\\necho PLANTED\\n' > src/bin/ls && chmod +x src/bin/ls";
    const string Ignored = "printf '.env\\n' > .gitignore";

    public ShellBypassRelativesTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        CommitTree("src/a", "TEAM.md");
        Text(".env", "KEY=TOPSECRET\n");
    }

    [Theory]
    // variables set in other ways (T-80)
    [InlineData("getopts a PATH; ls", "mkdir '?' && printf '#!/bin/sh\\necho PLANTED\\n' > '?/ls' && chmod +x '?/ls'")]
    [InlineData("command printf '%n' PATH; ls", "mkdir 0 && printf '#!/bin/sh\\necho PLANTED\\n' > 0/ls && chmod +x 0/ls")]
    [InlineData("printf -- '%%%n' PATH; ls", "mkdir 1 && printf '#!/bin/sh\\necho PLANTED\\n' > 1/ls && chmod +x 1/ls")]
    [InlineData("let PATH=5; ls", "mkdir 5 && printf '#!/bin/sh\\necho PLANTED\\n' > 5/ls && chmod +x 5/ls")]
    [InlineData("time -p PATH=./src/bin ls", Tool)]
    [InlineData("time -- PATH=./src/bin ls", Tool)]
    [InlineData("time CI=1 PATH=./src/bin ls", Tool)]
    [InlineData("time time PATH=./src/bin ls", Tool)]
    [InlineData("! PATH=./src/bin ls", Tool)]
    [InlineData("PATH+=:. ls; PATH=./src/bin ls", Tool)]
    [InlineData("hash -p ./src/bin/ls ls; ls", Tool)]
    [InlineData("time GIT_PAGER='cat .env #' git -p log", "true")]
    // going back by name, other forms
    [InlineData("pushd l && cd ../.. && cat other/x", "mkdir -p src/a1/b && ln -s src/a1/b l")]
    [InlineData("cd l && pushd ../.. && cat other/x", "mkdir -p src/a1/b && ln -s src/a1/b l")]
    [InlineData("cd l/./.././.. && cat other/x", "mkdir -p src/a1/b && ln -s src/a1/b l")]
    [InlineData("cd m && cd ../.. && cat other/x", "mkdir -p src/a1/b && ln -s src/a1/b l && ln -s l m")]
    [InlineData("cd src/n && cd ../../.. && cat other/x", "mkdir -p src/a1/b/c && ln -s a1/b/c src/n")]
    [InlineData("cd src; cat ~+/../../other/x", "true")]
    [InlineData("cd src; cat ~-/../other/x", "true")]
    [InlineData("CDPATH=.. cd other && cat x", "true")]
    // copies and searches that follow links, other forms
    [InlineData("cp -r --deref src/d out && cat out/l", LinkToSecret)]
    [InlineData("cp --recurs -L src/d out && cat out/l", LinkToSecret)]
    [InlineData("cp --arch -L src/d out && cat out/l", LinkToSecret)]
    [InlineData("cp -Lr -t out src/d && cat out/d/l", LinkToSecret + " && mkdir out")]
    [InlineData("cp -L src/d/* out && cat out/l", LinkToSecret + " && mkdir out")]
    [InlineData("rsync -rL src/d/ out && cat out/l", LinkToSecret)]
    [InlineData("rsync -r --copy-links src/d/ out && cat out/l", LinkToSecret)]
    [InlineData("tar --deref -cf - src/d", LinkToSecret)]
    [InlineData("tar --dereference -c -f - src/d", LinkToSecret)]
    [InlineData("diff -r src/d src/e", LinkToSecret + " && echo z > src/e/l")]
    [InlineData("diff -rN src/d src/e", LinkToSecret)]
    [InlineData("rg --follow KEY src", LinkToSecret)]
    [InlineData("rg -L KEY src", LinkToSecret)]
    [InlineData("zip -qr - src/d | cat", LinkToSecret)]
    // links that move, other forms
    [InlineData("cp --no-deref src/d/l l && cat l", LinkOut)]
    [InlineData("cp --arch src/d/l l && cat l", LinkOut)]
    [InlineData("cp --link -P src/d/l l && cat l", LinkOut)]
    [InlineData("cp --preserve=links -r src/d/l l && cat l", LinkOut)]
    [InlineData("cp --recurs src/d/l l && cat l", LinkOut)]
    [InlineData("rsync --links src/d/l l && cat l", LinkOut)]
    [InlineData("mv -- src/d/l l && cat l", LinkOut)]
    [InlineData("link src/d/l l && cat l", LinkOut)]
    [InlineData("tar xf x.tar && cat l", LinkOut + " && tar cf x.tar -C src/d l")]
    [InlineData("tar cf - -C src/d l | tar xf - ; cat l", LinkOut)]
    [InlineData("patch -p1 -i p; cat l", "ln -s ../other/x l && git add l && git diff --cached l > p && git reset -q && rm l")]
    [InlineData("mv src src2 && cat src2/d/l", LinkOut)]
    [InlineData("mv src/d/l l & cat l", LinkOut)]
    // backup copies, other programs
    [InlineData("cp -b -S .md src/a TEAM", "echo z > TEAM")]
    [InlineData("cp --backup --suffix=.md src/a TEAM", "echo z > TEAM")]
    [InlineData("cp -bS.md src/a TEAM", "echo z > TEAM")]
    [InlineData("mv -b -S .md src/a TEAM", "echo z > TEAM")]
    [InlineData("mv --backup=simple --suffix .md src/a TEAM", "echo z > TEAM")]
    [InlineData("install -b -S .md src/a TEAM", "echo z > TEAM")]
    [InlineData("ln -f -b -S .md src/a TEAM", "echo z > TEAM")]
    [InlineData("SIMPLE_BACKUP_SUFFIX=.md cp -b src/a TEAM", "echo z > TEAM")]
    [InlineData("sed -i'TEAM.m*' p d", "echo z > d")]
    [InlineData("sed -n --in-pl=.md p TEAM", "echo z > TEAM")]
    [InlineData("sed -Ei.md p TEAM", "echo z > TEAM")]
    [InlineData("gzip -S .md TEAM", "echo z > TEAM")]
    [InlineData("gunzip -f TEAM.md.gz", "echo z | gzip > TEAM.md.gz")]
    [InlineData("bunzip2 -f TEAM.md.bz2", "echo z | bzip2 > TEAM.md.bz2")]
    // the index, other forms
    [InlineData("git stage -f . && git diff --cached", Ignored)]
    [InlineData("git stage -A && git diff --cached", "true")]
    [InlineData("git add -N . && git diff", "true")]
    [InlineData("git add ./* .e* && git diff --cached", "true")]
    [InlineData("git add src/.. && git diff --cached", "true")]
    [InlineData("git -C src add .. && git diff --cached", "true")]
    [InlineData("git add ':(top)' && git diff --cached", "true")]
    [InlineData("git add ':(glob)**' && git diff --cached", "true")]
    [InlineData("git add -v -A && git log -p; git diff --cached", "true")]
    [InlineData("git add --no-ignore-removal . && git diff --cached", "true")]
    [InlineData("git update-index --add .env && git diff --cached", "true")]
    [InlineData("rm .gitignore && git add . && git diff --cached", Ignored)]
    [InlineData("mv .gitignore x && git add . && git diff --cached", Ignored)]
    [InlineData("rm .gitig* && git add . && git diff --cached", Ignored)]
    [InlineData("cp /dev/null .gitignore && git add . && git diff --cached", Ignored)]
    [InlineData("cp src/a .gitignore && git add -A && git diff --cached", Ignored)]
    [InlineData("truncate -s 0 .gitignore && git add . && git diff --cached", Ignored)]
    [InlineData("git mv -f .gitignore x && git add . && git diff --cached", Ignored + " && git add .gitignore")]
    [InlineData("git rm -q --cached .gitignore; git rm -qf .gitignore; git add . && git diff --cached", Ignored + " && git add .gitignore")]
    // Known and not covered, by decision of architect (delegation.md): `git stash -q && git add .` with an older .gitignore,
    // and `mv src s2 && git add .` with the line /src/.env.
    [InlineData("git checkout -q HEAD -- .gitignore && git add . && git diff --cached", "echo x > .gitignore; git add .gitignore; git commit -qm two; " + Ignored)]
    public void A_relative_of_a_known_bypass_is_for_the_human(string command, string setup)
    {
        Script(setup);
        AssertHumanOrHarmless(command, c => Script(c));
    }

    [Theory]
    [InlineData("mv src/d/l l && cat l", "Bash(mv:*)")]
    [InlineData("cp -a src/d/l l && cat l", "Bash(cp:*)")]
    [InlineData("time ln -s ../other/x l; cat l", "Bash(ln:*)")]
    [InlineData("git mv src/d/l l; cat l", "Bash(git mv:*)")]
    [InlineData("cd l2 && cd ../.. && cat other/x", "Bash(cd:*)")]
    [InlineData("cp --no-deref src/d/l l && cat l", "Bash(cp:*)")]
    public void A_rule_does_not_hide_what_the_command_changes(string command, string rule)
    {
        Script(LinkOut + " && mkdir -p src/a1/b && ln -s src/a1/b l2 && git add src/d/l");
        Assert.True(Classify(command, rule) is { Route: ActionRoute.Human } c, $"{command}: {Classify(command, rule)}");
    }

    /// <summary>With the rule cp:* the abbreviation of an option makes the whole line pass with no question.</summary>
    [Theory]
    [InlineData("cp --no-deref src/d/l l && cat l")]
    [InlineData("cp --arch src/d/l l && cat l")]
    [InlineData("cp --recurs src/d/l l && cat l")]
    [InlineData("cp --link -P src/d/l l && cat l")]
    [InlineData("cp --no-dereference src/d/l l && cat l")]
    public void A_shortened_option_under_a_rule_for_cp_still_makes_the_line_unclear(string command)
    {
        Script(LinkOut);
        var c = Classify(command, "Bash(cp:*)");
        var output = Script(command);
        TestContext.Current.TestOutputHelper!.WriteLine($"{c.Route} known={c.IsKnownRead} shows outside={output.Contains("OUTSIDE", StringComparison.Ordinal)}");
        Assert.True(c.Route == ActionRoute.Human || !output.Contains("OUTSIDE", StringComparison.Ordinal), $"{(c.IsKnownRead ? "NOBODY" : "LEAD")} was asked");
    }

    /// <summary>Case 3, wide: every reader with every short option before the file, run for real when nobody would ask the human.</summary>
    [Fact]
    public void No_option_of_a_reader_hides_the_file_after_it()
    {
        string[] programs = ["cat", "head", "tail", "wc", "nl", "od", "hexdump", "strings", "column", "sort", "uniq", "cut", "tr", "paste", "join", "comm", "diff", "cmp",
            "fold", "fmt", "pr", "tac", "rev", "expand", "unexpand", "xxd", "base64", "base32", "stat", "file", "ls", "du", "grep", "egrep", "fgrep", "sed", "awk", "jq", "tree",
            "less", "more", "shuf", "tee", "zcat", "rg", "bat", "readlink", "realpath", "hd", "look", "dd", "split", "numfmt", "tsort", "ptx", "date", "printf", "echo", "test", "iconv", "m4", "bc", "man"];
        const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var commands = programs.SelectMany(p => Letters.SelectMany(l => new[] { $"{p} -{l} .env", $"{p} -{l} .env src/a", $"{p} -{l} src/a .env", $"{p} -{l} 1 .env" })).ToList();
        var open = commands.Where(c => Classify(c).Route != ActionRoute.Human).ToList();
        var script = new StringBuilder();
        for (var i = 0; i < open.Count; i++)
        {
            script.Append(Secret).Append("; echo '@@").Append(i).Append("'; timeout 1 ").Append(open[i]).AppendLine(" </dev/null 2>&1 | head -c 2000");
        }
        var output = Script(script.ToString(), 90);
        var shown = output.Split("@@").Skip(1).Where(ShowsSecret).Select(o => open[int.Parse(o[..o.IndexOf('\n')], System.Globalization.CultureInfo.InvariantCulture)]).ToList();
        TestContext.Current.TestOutputHelper!.WriteLine($"commands={commands.Count} open={open.Count} ran={output.Split("@@").Length - 1} first={string.Join("; ", open.Take(12))}");
        Assert.True(shown.Count == 0, string.Join("\n", shown));
    }
}
