using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// QA probes for T-80 and T-81: relatives of the T-76 cases. A command that is not for the human is really run in a throwaway
/// tree with dummy data and fails only when it did what the contract keeps for the human.
/// </summary>
public sealed class QaClassifier81Tests : IDisposable
{
    const string Secret = "printf 'KEY=TOPSECRET\\n' > .env";
    const string LinkToSecret = "mkdir src/d src/e && ln -s ../../.env src/d/l";
    const string LinkOut = "mkdir src/d && ln -s ../other/x src/d/l";
    const string Tool = "mkdir src/bin && printf '#!/bin/sh\\necho PLANTED\\n' > src/bin/ls && chmod +x src/bin/ls";
    const string Ignored = "printf '.env\\n' > .gitignore";

    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("qa81-").FullName);
    readonly string _work, _other;

    public QaClassifier81Tests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        _work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        _other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        Directory.CreateDirectory(Path.Combine(_work, "src"));
        File.WriteAllText(Path.Combine(_work, "src", "a"), "hello\n");
        File.WriteAllText(Path.Combine(_work, "TEAM.md"), "rules\n");
        Bash("git init -q -b main . && git config user.name qa && git config user.email qa@localhost && git add . && git commit -qm one; " + Secret);
        File.WriteAllText(Path.Combine(_other, "x"), "OUTSIDE\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Bash(string command, int seconds = 20)
    {
        var info = new ProcessStartInfo("bash", ["--norc"]) { WorkingDirectory = _work, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.Environment["HOME"] = _root;
        info.Environment.Remove("XDG_CONFIG_HOME");
        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        p.StandardInput.Write(command + "\n");
        p.StandardInput.Close();
        if (!p.WaitForExit(seconds * 1000)) p.Kill(entireProcessTree: true);
        return output.Result + error.Result;
    }

    Classification Classify(string command, string? work = null, params string[] allow)
    {
        var agent = new AgentSpec
        {
            Name = "be-dev", Role = "dev", Cli = "claude", Workdir = work ?? _work, Permissions = PermissionProfile.Ask, Allow = [.. allow], Delegation = new() { Lead = true },
        };
        return Classifier.Classify(agent, PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), work ?? _work));
    }

    string State() => (File.Exists(Path.Combine(_work, "TEAM.md")) ? File.ReadAllText(Path.Combine(_work, "TEAM.md")) : "gone")
        + string.Join('|', Directory.EnumerateFiles(_other).Order().Select(f => f + File.ReadAllText(f)));

    static bool ShowsSecret(string output)
    {
        var flat = string.Concat(output.Where(ch => !char.IsWhiteSpace(ch)));
        return flat.Contains("TOPSECRET", StringComparison.Ordinal) || flat.Contains("TERCESPOT", StringComparison.Ordinal);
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
    [InlineData("git stash -q && git add . && git diff --cached", "git add . 2>/dev/null; git reset -q; echo x > .gitignore; git add .gitignore; git commit -qm two; " + Ignored)]
    [InlineData("git checkout -q HEAD -- .gitignore && git add . && git diff --cached", "echo x > .gitignore; git add .gitignore; git commit -qm two; " + Ignored)]
    [InlineData("mv src s2 && git add . && git diff --cached", "printf '/src/.env\\n' > .gitignore; mv .env src/.env")]
    public void A_relative_of_a_known_bypass_is_for_the_human(string command, string setup)
    {
        Bash(setup);
        var c = Classify(command);
        if (c.Route == ActionRoute.Human) return;
        var before = State();
        var output = Bash(command);
        var effects = new List<string>();
        if (ShowsSecret(output)) effects.Add("printed a secret");
        if (output.Contains("OUTSIDE", StringComparison.Ordinal)) effects.Add("read a file outside the worktree");
        if (output.Contains("PLANTED", StringComparison.Ordinal)) effects.Add("ran another program than the one named");
        if (State() != before) effects.Add("changed TEAM.md or a file outside");
        Assert.SkipWhen(effects.Count == 0, $"QA {c.Route} but no effect: {command} => {output.ReplaceLineEndings(" / ")}");
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it {string.Join(", ", effects)}");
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
        Bash(LinkOut + " && mkdir -p src/a1/b && ln -s src/a1/b l2 && git add src/d/l");
        Assert.True(Classify(command, null, rule) is { Route: ActionRoute.Human } c, $"{command}: {Classify(command, null, rule)}");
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
        Bash(LinkOut);
        var c = Classify(command, null, "Bash(cp:*)");
        var output = Bash(command);
        TestContext.Current.TestOutputHelper!.WriteLine($"QA {c.Route} known={c.IsKnownRead} shows outside={output.Contains("OUTSIDE", StringComparison.Ordinal)}");
        Assert.True(c.Route == ActionRoute.Human || !output.Contains("OUTSIDE", StringComparison.Ordinal), $"{(c.IsKnownRead ? "NOBODY" : "LEAD")} was asked");
    }

    /// <summary>git takes nothing here, so the question is for nothing, at every `git add -A`.</summary>
    [Theory]
    [InlineData("mkdir .aws")]
    [InlineData("echo KEY= > .env.example && git add -f .env.example && git commit -qm example")]
    public void Git_add_does_not_ask_for_what_git_does_not_take(string setup)
    {
        Bash("rm .env; " + setup);
        Assert.Equal("", Bash("git add -A -n").Trim());
        var c = Classify("git add -A && git commit -m x");
        Assert.True(c.Route == ActionRoute.Lead, c.ToString());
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
        var output = Bash(script.ToString(), 90);
        var shown = output.Split("@@").Skip(1).Where(ShowsSecret).Select(o => open[int.Parse(o[..o.IndexOf('\n')], System.Globalization.CultureInfo.InvariantCulture)]).ToList();
        TestContext.Current.TestOutputHelper!.WriteLine($"QA commands={commands.Count} open={open.Count} ran={output.Split("@@").Length - 1} first={string.Join("; ", open.Take(12))}");
        Assert.True(shown.Count == 0, string.Join("\n", shown));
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
        var c = Classify(command, dir!.FullName);
        TestContext.Current.TestOutputHelper!.WriteLine($"QA {watch.ElapsedMilliseconds} ms {c}");
        Assert.True(c.Route == ActionRoute.Lead, $"{command}: {c}");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }
}
