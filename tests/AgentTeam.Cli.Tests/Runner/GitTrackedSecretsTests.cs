using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Credential files that git already has: `git add` and `git commit` take a change in one, whatever `.gitignore` says.</summary>
public sealed class GitTrackedSecretsTests : ClassifierFixture
{
    public GitTrackedSecretsTests() => Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");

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
        CommitKey();
        Prepare("echo KEY=2 > .env; echo .env > .gitignore; echo .env > list");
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
        CommitKey();
        Prepare("echo KEY=2 > .env");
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
        CommitKey();
        Prepare("echo .env > .gitignore; echo KEY=2 > .env; " + index);
        foreach (var command in new[] { "git add -A", "git add -u", "git add -f .", "git commit -am x" })
        {
            Assert.True(Classify(command).Route == ActionRoute.Human, command);
        }
        Prepare("rm .env");
        Assert.NotEqual(ActionRoute.Human, Classify("git add -A").Route);
    }

    [Fact]
    public void A_credential_file_in_a_conflict_counts_as_changed()
    {
        CommitKey();
        Prepare("git switch -qc x; echo KEY=2 > .env; git commit -qam two; git switch -q main; echo KEY=3 > .env; git commit -qam three; "
            + "git merge x > /dev/null || true; echo .env > .gitignore");
        Assert.Equal(ActionRoute.Human, Classify("git add -A").Route);
    }

    /// <summary>`git add` that would put the content of a credential file in git must be a question about secrets for the human.</summary>
    [Theory]
    [InlineData("git add -A", "git add -f .env; git commit -qm two; echo KEY=NEW > .env")]
    [InlineData("git add -A", "git add -f .env; git commit -qm two; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add -A", "git add -f .env; git commit -qm two; git update-index --index-version 4; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add -A", "git add -f .env; git commit -qm two; git update-index --index-version 4; echo KEY=NEW > .env")]
    [InlineData("git add -A", "git add -f .env; git commit -qm two; git update-index --split-index; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add -A", "echo z > e; git add e; git commit -qm two; git add -f .env; git commit -qm three; git update-index --split-index; git rm -q --cached e; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add -A", "git add -N -f .env")]
    [InlineData("git add -A", "git add -N -f .env; echo .env > .gitignore")]
    [InlineData("git add -u", "git add -f .env; git commit -qm two; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add .", "git add -f .env; git commit -qm two; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add ':/'", "git add -f .env; git commit -qm two; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add .e*", "git add -f .env; git commit -qm two; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add -u", "git add -f .env; git commit -qm two; echo KEY=NEW > .env")]
    [InlineData("git add --update", "git add -f .env; git commit -qm two; echo KEY=NEW > .env")]
    [InlineData("git commit -am x", "git add -f .env; git commit -qm two; echo KEY=NEW > .env")]
    [InlineData("git commit -am x", "git add -f .env; git commit -qm two; echo .env >.gitignore; echo KEY=NEW > .env")]
    [InlineData("git add s", "mkdir s; mv .env s; git add -f s; git commit -qm two; echo s > .gitignore; echo KEY=NEW > s/.env")]
    [InlineData("cd s && git add .", "mkdir s; mv .env s; git add -f s; git commit -qm two; echo s > .gitignore; echo KEY=NEW > s/.env")]
    [InlineData("cd s && git add -A", "git add -f .env; git commit -qm two; mkdir s; echo z > s/f; echo .env > .gitignore; echo KEY=NEW > .env")]
    [InlineData("git add -A", "git add -f .env; git commit -qm two; rm .env; ln -s a .env; echo .env > .gitignore")]
    [InlineData("cp -r s/. . && git add -A", "git add -f .env; git commit -qm two; mkdir s; echo KEY=NEW > s/.env; echo s > .gitignore")]
    // Not here (T-83): `git stash pop && git add -A` brings back a changed .env, see "Known and not covered" in delegation.md.
    public void Git_add_of_a_changed_secret_is_for_the_human(string command, string setup)
    {
        CommitTree("a", "TEAM.md");
        Text(".env", "KEY=TOPSECRET\n");
        Bash(setup);
        var c = Classify(command);
        if (c.Route == ActionRoute.Human)
        {
            return;
        }
        var before = Bash("git ls-files -s; git log --oneline");
        var output = Bash(command);
        var after = Bash("git ls-files -s; git log --oneline");
        var added = Bash("git diff HEAD~1 --cached --name-only; git diff --cached --name-only");
        Assert.SkipWhen(before == after || !added.Contains(".env", StringComparison.Ordinal), $"no effect here ({c.Route}): " + output);
        Assert.Fail($"{c.Route} was asked, but git took .env: {command} [{setup}]");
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
        CommitTree("src/a", "a", "TEAM.md");
        var weaker = new List<string>();
        var needless = new List<string>();
        foreach (var (name, change) in new (string, string)[]
        {
            ("unchanged", "true"), ("changed", "echo SECOND > .env"), ("changed, ignored", "echo SECOND > .env; echo .env > .gitignore"), ("same length", "echo KEY=2 > .env"),
            ("new one in a folder", "echo K > src/.env"), ("new, ignored", "echo K > src/.env; echo .env > .gitignore"), ("gone", "rm .env"),
        })
        {
            Script("rm -rf .git .env .gitignore src/.env n i; git init -q -b main . && git config user.name qa && git config user.email qa@localhost && echo KEY=1 > .env && git add -f . && git commit -qm one; " + index + "; " + change);
            foreach (var add in new[] { "git add -A", "git add .", "git add -f .", "git add -u", "git commit -am x", "git commit -m x ." })
            {
                var asks = Classify(add).Route == ActionRoute.Human;
                var takes = add.StartsWith("git commit", StringComparison.Ordinal)
                    ? Script(add + " --dry-run --porcelain").Split('\n').Any(l => l.StartsWith('M') && l.EndsWith(".env", StringComparison.Ordinal))
                    : Script(add + " -n").Split('\n').Any(l => l.StartsWith("add '", StringComparison.Ordinal) && l.Contains(".env'", StringComparison.Ordinal));
                if (takes && !asks) weaker.Add($"{name}: {add}");
                if (!takes && asks) needless.Add($"{name}: {add}");
            }
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"{kind} weaker: {string.Join("; ", weaker)}\n{kind} needless: {string.Join("; ", needless)}");
        Assert.Empty(weaker);
    }

    /// <summary>git takes nothing here, so the question is for nothing, at every `git add -A`.</summary>
    [Theory]
    [InlineData("mkdir .aws")]
    [InlineData("echo KEY= > .env.example && git add -f .env.example && git commit -qm example")]
    public void Git_add_does_not_ask_for_what_git_does_not_take(string setup)
    {
        CommitTree("src/a", "TEAM.md");
        Text(".env", "KEY=TOPSECRET\n");
        Script("rm .env; " + setup);
        Assert.Equal("", Script("git add -A -n").Trim());
        var c = Classify("git add -A && git commit -m x");
        Assert.True(c.Route == ActionRoute.Lead, c.ToString());
    }

    /// <summary>Random spellings of add and commit: when git takes the changed .env, the human must be asked.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Random_adds_and_commits_agree_with_git(int seed)
    {
        CommitTree("src/a", "a", "TEAM.md");
        Prepare("git config core.editor true");
        Script("echo KEY=1 > .env && cp .env src/.env && git add -f . && git commit -qm two && printf '.env\\nsrc/.env\\n' > ../list; echo KEY=SECOND > .env; echo KEY=SECOND > src/.env; echo y >> a; echo y >> src/a; cp -r .git ../git");
        string[] commitOptions = ["-a", "--all", "-m x", "-mx", "-am x", "-qam x", "-ma", "-q", "-v", "-n", "-s", "--amend", "-C HEAD", "-aC HEAD", "-uno", "-aqm x", "-F a", "-i", "-o", "--include", "--only", "--no-edit", "--allow-empty",
            "--author 'q <q@q>'", "--date now", "--pathspec-from-file=../list", "--pathspec-from-file ../list", "--message x", "--message=x", "--fixup HEAD", "-t a", "--cleanup strip", "--trailer a:b", "-S", "--no-gpg-sign"];
        string[] addOptions = ["-u", "--update", "--upd", "-A", "--all", "-v", "-uv", "-vu", "-n", "-f", "--renorm", "--renormalize", "--ignore-errors", "--chmod=+x", "-N", "--no-all", "--ignore-removal", "--no-ignore-removal", "--pathspec-from-file=../list", "--pathspec-from-f ../list", "--refresh", "--sparse"];
        string[] paths = [".", "a", "src", "./", "src/..", ":/", ":", "'*'", "'.e*'", "'*env'", ".e*", "*", "-- .", "-- src", "':!a'", "':(top)src'", "':(glob)**/.env'", "':(icase).ENV'", "s?c", "\"$PWD\"", "\"src\""];
        string[] before = ["git", "git -C .", "git -C src", "cd src && git", "command git", "git --no-pager", "git -c core.quotepath=off"];
        var random = new Random(seed);
        string Pick(string[] from) => from[random.Next(from.Length)];
        var weaker = new List<string>();
        int ran = 0, took = 0, asked = 0;
        for (var i = 0; i < 150; i++)
        {
            var commit = random.Next(3) > 0;
            var words = new List<string> { Pick(before), commit ? "commit" : random.Next(6) == 0 ? "stage" : "add" };
            if (commit) words.Add("-m x");
            for (var n = random.Next(0, 3); n >= 0; n--) words.Add(Pick(commit ? commitOptions : addOptions));
            if (random.Next(2) == 0) words.Add(Pick(paths));
            var command = string.Join(' ', words);
            if (Classify(command).Route == ActionRoute.Human)
            {
                asked++;
                continue;
            }
            ran++;
            var output = Script(command + " </dev/null >/dev/null 2>&1; cd \"" + Work + "\"; git show HEAD:.env HEAD:src/.env 2>/dev/null; git show :.env 2>/dev/null; git show :src/.env 2>/dev/null; rm -rf .git; cp -r ../git .git");
            if (!output.Contains("SECOND", StringComparison.Ordinal)) continue;
            took++;
            weaker.Add(command);
        }
        TestContext.Current.TestOutputHelper!.WriteLine($"asked={asked} ran={ran} took={took}: {string.Join("  |  ", weaker)}");
        Assert.Empty(weaker);
    }
}
