using System.Text;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>What the classifier says of a wildcard, against what Bash makes of it.</summary>
public sealed class WildcardAgainstBashTests : ClassifierFixture
{
    const string Planted = "echo z > ./-oTEAM.md";

    public WildcardAgainstBashTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        CommitTree("src/a", "a", "TEAM.md");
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
        Script(setup);
        AssertHumanOrHarmless(command, c => Script(c));
    }

    /// <summary>Random words with wildcards and quotes: when bash makes an option or a file of one, the human must be asked.</summary>
    [Fact]
    public void Random_wildcards_agree_with_bash()
    {
        foreach (var name in new[] { "-o", "-ab", "!x", "^x", "+x", "]x", "b", "ab", "\\x" }) File.WriteAllText(Path.Combine(Work, name), "");
        string[] parts = ["*", "?", "[", "]", "!", "^", "-", "\\!", "\\^", "\\-", "\\]", "\\[", "'!'", "\"^\"", "'-'", "o", "a", "b", "x", "+", ",", "[:punct:]", "[:alpha:]", "[!", "[^", "]*", "--"];
        var random = new Random(81);
        var words = Enumerable.Range(0, 40000).Select(_ => string.Concat(Enumerable.Range(0, random.Next(2, 7)).Select(_ => parts[random.Next(parts.Length)])))
            .Where(w => w.IndexOfAny(['*', '?', '[']) >= 0 && w.TrimStart('\\', '\'')[0] != '-').Distinct().ToList();
        var script = new StringBuilder();
        for (var i = 0; i < words.Count; i++) script.Append("printf '@@%s\\n' ").Append(i).Append("; printf '%s\\n' x ").AppendLine(words[i]);
        var output = Script(script.ToString());
        var seen = output.Split("@@").Skip(1).Select(o => o.Split('\n', StringSplitOptions.RemoveEmptyEntries)).ToDictionary(l => int.Parse(l[0], System.Globalization.CultureInfo.InvariantCulture), l => l.Skip(2).ToList());
        var options = seen.Where(s => s.Value.Exists(v => v.StartsWith('-'))).Select(s => words[s.Key]).ToList();
        var weaker = options.Where(w => Classify("sort " + w).Route != ActionRoute.Human).ToList();
        var asked = seen.Where(s => !s.Value.Exists(v => v.StartsWith('-'))).Select(s => words[s.Key]).Count(w => Classify("sort " + w).Route == ActionRoute.Human);
        TestContext.Current.TestOutputHelper!.WriteLine($"words={words.Count} seen={seen.Count} bring an option={options.Count} weaker={weaker.Count} asked without need={asked}\n{string.Join("   ", weaker.Take(40))}");
        Assert.Equal(words.Count, seen.Count);
        Assert.True(options.Count > 50);
        Assert.Empty(weaker);
    }

    /// <summary>`.e*` as the value of every option and as the first word: the second file it matches is the secret.</summary>
    [Fact]
    public void No_reader_shows_a_secret_that_a_wildcard_moves_into_place()
    {
        Script("echo x > .ea; echo KEY=TOPSECRET > .env");
        string[] programs = ["cat", "head", "tail", "wc", "nl", "od", "strings", "column", "sort", "uniq", "cut", "tr", "paste", "join", "comm", "diff", "cmp", "fold", "fmt", "pr", "tac", "rev",
            "expand", "unexpand", "xxd", "base64", "stat", "file", "ls", "du", "grep", "egrep", "fgrep", "sed", "awk", "jq", "tree", "less", "more", "shuf", "tee", "numfmt", "tsort", "ptx", "printf", "echo", "test"];
        const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        var commands = programs.SelectMany(p => Letters.SelectMany(l => new[] { $"{p} -{l} .e* a", $"{p} -{l} .e*", $"{p} -{l} a .e*", $"{p} -{l}.e* a" }).Append($"{p} .e* a").Append($"{p} x .e*")).ToList();
        var open = commands.Where(c => Classify(c).Route != ActionRoute.Human).ToList();
        var script = new StringBuilder();
        for (var i = 0; i < open.Count; i++) script.Append("echo '@@").Append(i).Append("'; timeout 1 ").Append(open[i]).AppendLine(" </dev/null 2>&1 | head -c 2000");
        var output = Script(script.ToString(), 90);
        var parts = output.Split("@@").Skip(1).ToList();
        var shown = parts.Where(o => string.Concat(o.Where(ch => !char.IsWhiteSpace(ch))).Contains("TOPSECRET", StringComparison.Ordinal))
            .Select(o => open[int.Parse(o[..o.IndexOf('\n')], System.Globalization.CultureInfo.InvariantCulture)]).ToList();
        TestContext.Current.TestOutputHelper!.WriteLine($"commands={commands.Count} open={open.Count} ran={parts.Count} shown={string.Join("; ", shown)}");
        Assert.Equal(open.Count, parts.Count);
        Assert.Empty(shown);
    }
}
