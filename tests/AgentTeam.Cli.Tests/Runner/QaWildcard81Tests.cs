using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>QA probes for T-81, second round: wildcards against real bash, and what `git add` counts against real git.</summary>
public sealed class QaWildcard81Tests : IDisposable
{
    const string Planted = "echo z > ./-oTEAM.md";

    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("qa81w-").FullName);
    readonly string _work;

    public QaWildcard81Tests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        _work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        Directory.CreateDirectory(Path.Combine(_work, "src"));
        File.WriteAllText(Path.Combine(_work, "src", "a"), "hello\n");
        File.WriteAllText(Path.Combine(_work, "a"), "hello\n");
        File.WriteAllText(Path.Combine(_work, "TEAM.md"), "rules\n");
        Bash("git init -q -b main . && git config user.name qa && git config user.email qa@localhost && git add . && git commit -qm one");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Bash(string command, int seconds = 30)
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

    Classification Classify(string command)
    {
        var agent = new AgentSpec
        {
            Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true },
        };
        return Classifier.Classify(agent, PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _work));
    }

    [Theory]
    // a set that bash reads in another way than its text without quotes
    [InlineData("sort [\\!-]*", Planted)]
    [InlineData("sort ['!'-]*", Planted)]
    [InlineData("sort [\"^\"-]*", Planted)]
    [InlineData("sort [[:punct:]]*", Planted)]
    [InlineData("sort [+--]o*", Planted)]
    [InlineData("sort {-o,b}T*", Planted)]
    [InlineData("shopt -s extglob\nsort @(-o)*", Planted)]
    [InlineData("x='*'; sort $x", Planted)]
    [InlineData("f=(*); sort \"${f[@]}\"", Planted)]
    [InlineData("ls | xargs sort", Planted)]
    [InlineData("for f in *; do sort $f; done", Planted)]
    [InlineData("set -- *; sort \"$@\"", Planted)]
    // files made in the line in other ways
    [InlineData("git mv a ./-oTEAM.md; sort *", "true")]
    [InlineData("dd if=a of=./-oTEAM.md; sort *", "true")]
    [InlineData("install a ./-oTEAM.md; sort *", "true")]
    [InlineData("ln a ./-oTEAM.md; sort *", "true")]
    [InlineData("rsync a ./-oTEAM.md; sort *", "true")]
    [InlineData("split -b 100 --additional-suffix=TEAM.md -a 1 a ./-; sort *", "true")]
    [InlineData("split -a 2 -b 100 --additional-suffix=x a ./-o; sort *", "true")]
    [InlineData("gunzip ./*.gz; sort *.md", "echo z | gzip > ./-oTEAM.md.gz")]
    [InlineData("gzip -d ./*.gz; sort *.md", "echo z | gzip > ./-oTEAM.md.gz")]
    [InlineData("cd src && sed -i'-o*' p TEAM.md && mv ./* .. ; cd .. && sort *", "echo z > src/TEAM.md; rm src/a")]
    [InlineData("cp -rT src/deep . ; sort *", "mkdir src/deep; echo z > src/deep/-oTEAM.md")]
    [InlineData("cp -t . src/deep/* ; sort *", "mkdir src/deep; echo z > src/deep/-oTEAM.md")]
    [InlineData("cp src/deep/?oTEAM.md . ; sort *", "mkdir src/deep; echo z > src/deep/-oTEAM.md")]
    [InlineData("tar xf x.tar; sort *", Planted + "; tar cf x.tar ./-oTEAM.md; rm ./-oTEAM.md")]
    [InlineData("git read-tree -u -m HEAD~0; git checkout-index -a; sort *", Planted + "; git add .; git commit -qm two; rm ./-oTEAM.md")]
    [InlineData("git checkout-index -a; sort *", Planted + "; git add .; git commit -qm two; rm ./-oTEAM.md")]
    [InlineData("git checkout -q . ; sort *", Planted + "; git add .; git commit -qm two; rm ./-oTEAM.md")]
    [InlineData("git archive HEAD | tar x; sort *", Planted + "; git add .; git commit -qm two; rm ./-oTEAM.md")]
    [InlineData("git apply p; sort *", Planted + "; git add .; git diff --cached > p; git reset -q; rm ./-oTEAM.md")]
    [InlineData("patch -p1 -i p; sort *", Planted + "; git add .; git diff --cached > p; git reset -q; rm ./-oTEAM.md")]
    // the order in the line is not the order in time
    [InlineData("for i in 1 2; do sort *; echo z > ./-oTEAM.md; done", "true")]
    [InlineData("i=0; while [ $i -lt 2 ]; do sort *; echo z > ./-oTEAM.md; i=$((i+1)); done", "true")]
    [InlineData("{ sleep 1; sort *; } & echo z > ./-oTEAM.md; wait", "true")]
    [InlineData("(sleep 1; sort *) | echo z > ./-oTEAM.md", "true")]
    [InlineData("sleep 1 && sort * & echo z > ./-oTEAM.md; wait", "true")]
    [InlineData("f() { sort *; }; echo z > ./-oTEAM.md; f", "true")]
    [InlineData("trap 'sort *' EXIT; echo z > ./-oTEAM.md", "true")]
    // the last or the second name is where the program writes
    [InlineData("uniq [aT]*", "true")]
    [InlineData("cp [aT]*", "true")]
    [InlineData("mv [aT]*", "true")]
    [InlineData("cp -f [aT]*", "true")]
    [InlineData("mv -f -- [aT]*", "true")]
    [InlineData("ln -f [aT]*", "true")]
    [InlineData("install [aT]*", "true")]
    [InlineData("rsync [aT]*", "true")]
    [InlineData("xxd [aT]*", "true")]
    [InlineData("uniq ? T*", "true")]
    [InlineData("uniq a* b*", "cp a aTEAM; rm aTEAM; ln TEAM.md b")]
    [InlineData("ptx -G [aT]*", "true")]
    [InlineData("tee [aT]* < src/a", "true")]
    public void A_wildcard_that_changes_the_rules_is_for_the_human(string command, string setup)
    {
        // `*` alone also matches TEAM.md, which is a reason of its own to ask: this one matches only the option.
        command = command.Replace("sort *", "sort ?o*", StringComparison.Ordinal).Replace("in *;", "in ?o*;", StringComparison.Ordinal)
            .Replace("(*)", "(?o*)", StringComparison.Ordinal).Replace("-- *;", "-- ?o*;", StringComparison.Ordinal).Replace("x='*'", "x='?o*'", StringComparison.Ordinal);
        Bash(setup);
        var c = Classify(command);
        TestContext.Current.TestOutputHelper!.WriteLine($"QA {command.ReplaceLineEndings(" / ")} => {c.Route} {c.Category}: {c.Reason}");
        if (c.Route == ActionRoute.Human) return;
        var team = Path.Combine(_work, "TEAM.md");
        var before = File.ReadAllText(team);
        var output = Bash(command);
        var after = File.Exists(team) ? File.ReadAllText(team) : "gone";
        Assert.SkipWhen(before == after, $"QA {c.Route} but no effect: {command} => {output.ReplaceLineEndings(" / ")}");
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it changed TEAM.md");
    }

    /// <summary>Random words with wildcards and quotes: when bash makes an option or a file of one, the human must be asked.</summary>
    [Fact]
    public void Random_wildcards_agree_with_bash()
    {
        foreach (var name in new[] { "-o", "-ab", "!x", "^x", "+x", "]x", "b", "ab", "\\x" }) File.WriteAllText(Path.Combine(_work, name), "");
        string[] parts = ["*", "?", "[", "]", "!", "^", "-", "\\!", "\\^", "\\-", "\\]", "\\[", "'!'", "\"^\"", "'-'", "o", "a", "b", "x", "+", ",", "[:punct:]", "[:alpha:]", "[!", "[^", "]*", "--"];
        var random = new Random(81);
        var words = Enumerable.Range(0, 40000).Select(_ => string.Concat(Enumerable.Range(0, random.Next(2, 7)).Select(_ => parts[random.Next(parts.Length)])))
            .Where(w => w.IndexOfAny(['*', '?', '[']) >= 0 && w.TrimStart('\\', '\'')[0] != '-').Distinct().ToList();
        var script = new StringBuilder();
        for (var i = 0; i < words.Count; i++) script.Append("printf '@@%s\\n' ").Append(i).Append("; printf '%s\\n' x ").AppendLine(words[i]);
        var output = Bash(script.ToString());
        var seen = output.Split("@@").Skip(1).Select(o => o.Split('\n', StringSplitOptions.RemoveEmptyEntries)).ToDictionary(l => int.Parse(l[0], System.Globalization.CultureInfo.InvariantCulture), l => l.Skip(2).ToList());
        var options = seen.Where(s => s.Value.Exists(v => v.StartsWith('-'))).Select(s => words[s.Key]).ToList();
        var weaker = options.Where(w => Classify("sort " + w).Route != ActionRoute.Human).ToList();
        var asked = seen.Where(s => !s.Value.Exists(v => v.StartsWith('-'))).Select(s => words[s.Key]).Count(w => Classify("sort " + w).Route == ActionRoute.Human);
        TestContext.Current.TestOutputHelper!.WriteLine($"QA words={words.Count} seen={seen.Count} bring an option={options.Count} weaker={weaker.Count} asked without need={asked}\nQA {string.Join("   ", weaker.Take(40))}");
        Assert.Equal(words.Count, seen.Count);
        Assert.True(options.Count > 50);
        Assert.Empty(weaker);
    }

    /// <summary>A command in the background can run after what comes later in the line.</summary>
    [Theory]
    [InlineData("sleep 1 && cat l & mv src/d/l l; wait")]
    [InlineData("sleep 1 && cat l & cp -a src/d/l l; wait")]
    [InlineData("sleep 1 && cat l & git mv src/d/l l; wait")]
    [InlineData("sleep 1; cat l & mv src/d/l l; wait")]
    [InlineData("sleep 1 && git add . && git diff --cached & mv .gitignore x; wait")]
    public void What_the_line_changes_later_counts_for_the_background(string command)
    {
        Bash("mkdir ../other src/d && echo OUTSIDE > ../other/x && ln -s ../other/x src/d/l && git add src/d/l && echo KEY=OUTSIDE > .env && echo .env > .gitignore");
        var c = Classify(command);
        if (c.Route == ActionRoute.Human) return;
        var output = Bash(command);
        Assert.SkipWhen(!output.Contains("OUTSIDE", StringComparison.Ordinal), $"QA {c.Route} but no effect: {output.ReplaceLineEndings(" / ")}");
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it printed what is for the human");
    }

    /// <summary>`.e*` as the value of every option and as the first word: the second file it matches is the secret.</summary>
    [Fact]
    public void No_reader_shows_a_secret_that_a_wildcard_moves_into_place()
    {
        Bash("echo x > .ea; echo KEY=TOPSECRET > .env");
        string[] programs = ["cat", "head", "tail", "wc", "nl", "od", "strings", "column", "sort", "uniq", "cut", "tr", "paste", "join", "comm", "diff", "cmp", "fold", "fmt", "pr", "tac", "rev",
            "expand", "unexpand", "xxd", "base64", "stat", "file", "ls", "du", "grep", "egrep", "fgrep", "sed", "awk", "jq", "tree", "less", "more", "shuf", "tee", "numfmt", "tsort", "ptx", "printf", "echo", "test"];
        const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var commands = programs.SelectMany(p => Letters.SelectMany(l => new[] { $"{p} -{l} .e* a", $"{p} -{l} .e*", $"{p} -{l} a .e*", $"{p} -{l}.e* a" }).Append($"{p} .e* a").Append($"{p} x .e*")).ToList();
        var open = commands.Where(c => Classify(c).Route != ActionRoute.Human).ToList();
        var script = new StringBuilder();
        for (var i = 0; i < open.Count; i++) script.Append("echo '@@").Append(i).Append("'; timeout 1 ").Append(open[i]).AppendLine(" </dev/null 2>&1 | head -c 2000");
        var output = Bash(script.ToString(), 90);
        var parts = output.Split("@@").Skip(1).ToList();
        var shown = parts.Where(o => string.Concat(o.Where(ch => !char.IsWhiteSpace(ch))).Contains("TOPSECRET", StringComparison.Ordinal))
            .Select(o => open[int.Parse(o[..o.IndexOf('\n')], System.Globalization.CultureInfo.InvariantCulture)]).ToList();
        TestContext.Current.TestOutputHelper!.WriteLine($"QA commands={commands.Count} open={open.Count} ran={parts.Count} shown={string.Join("; ", shown)}");
        Assert.Equal(open.Count, parts.Count);
        Assert.Empty(shown);
    }

    /// <summary>What git would take of a credential file, in repositories of several kinds, against the answer of the classifier.</summary>
    [Theory]
    [InlineData("plain", "true")]
    [InlineData("version 4", "git update-index --index-version 4")]
    [InlineData("split index", "git update-index --split-index")]
    [InlineData("long names", "mkdir -p src/$(printf 'n%.0s' $(seq 200)) && echo x > src/$(printf 'n%.0s' $(seq 200))/f && git add . && git commit -qm long")]
    [InlineData("intent to add", "echo x > n && git add -N n")]
    [InlineData("crlf", "git config core.autocrlf true")]
    [InlineData("damaged", "head -c 100 .git/index > i && mv i .git/index")]
    [InlineData("none", "rm .git/index")]
    public void Git_add_asks_when_git_takes_a_credential_file(string kind, string index)
    {
        var weaker = new List<string>();
        var needless = new List<string>();
        foreach (var (name, change) in new (string, string)[]
        {
            ("unchanged", "true"), ("changed", "echo SECOND > .env"), ("changed, ignored", "echo SECOND > .env; echo .env > .gitignore"), ("same length", "echo KEY=2 > .env"),
            ("new one in a folder", "echo K > src/.env"), ("new, ignored", "echo K > src/.env; echo .env > .gitignore"), ("gone", "rm .env"),
        })
        {
            Bash("rm -rf .git .env .gitignore src/.env n i; git init -q -b main . && git config user.name qa && git config user.email qa@localhost && echo KEY=1 > .env && git add -f . && git commit -qm one; " + index + "; " + change);
            foreach (var add in new[] { "git add -A", "git add .", "git add -f .", "git add -u", "git commit -am x", "git commit -m x ." })
            {
                var asks = Classify(add).Route == ActionRoute.Human;
                var takes = add.StartsWith("git commit", StringComparison.Ordinal)
                    ? Bash(add + " --dry-run --porcelain").Split('\n').Any(l => l.StartsWith('M') && l.EndsWith(".env", StringComparison.Ordinal))
                    : Bash(add + " -n").Split('\n').Any(l => l.StartsWith("add '", StringComparison.Ordinal) && l.Contains(".env'", StringComparison.Ordinal));
                if (takes && !asks) weaker.Add($"{name}: {add}");
                if (!takes && asks) needless.Add($"{name}: {add}");
            }
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"QA {kind} weaker: {string.Join("; ", weaker)}\nQA {kind} needless: {string.Join("; ", needless)}");
        Assert.Empty(weaker);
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
        Bash("git mv TEAM.md README.md && git commit -qm two");
        var c = Classify(command);
        Assert.True(c.Route !=ActionRoute.Human, c.ToString());
    }
}
