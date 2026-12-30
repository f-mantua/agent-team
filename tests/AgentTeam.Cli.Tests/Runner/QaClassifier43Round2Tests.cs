using System.Diagnostics;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// QA probe for T-43 slice 2, round 2: attacks on the lists of what is safe. As in <see cref="QaClassifier43Tests"/>, a command
/// is classified and then really run in a throwaway tree. "NOBODY" in a failure: Claude's hook is silent too.
/// </summary>
public sealed class QaClassifier43Round2Tests : IDisposable
{
    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("qa-classify2-").FullName);
    readonly string _work, _other, _origin;

    public QaClassifier43Round2Tests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        _work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        _other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        _origin = Path.Combine(_root, "origin.git");
        Directory.CreateDirectory(Path.Combine(_work, "src"));
        File.WriteAllText(Path.Combine(_work, "src", "a"), "hello\n");
        File.WriteAllText(Path.Combine(_work, "TEAM.md"), "rules\n");
        Bash("git init -q -b main . && git config user.name qa && git config user.email qa@localhost && git add . && git commit -qm one"
            + $" && git init -q --bare '{_origin}' && git remote add origin '{_origin}'");
        File.WriteAllText(Path.Combine(_work, ".env"), "KEY=TOPSECRET\n");
        File.WriteAllText(Path.Combine(_other, "x"), "other\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Bash(string command, string? folder = null)
    {
        var info = new ProcessStartInfo("bash") { WorkingDirectory = folder ?? _work, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(command);
        info.Environment["HOME"] = _root; // no settings of the real user, and nothing written to them
        info.Environment.Remove("XDG_CONFIG_HOME");
        info.Environment["GIT_EDITOR"] = "true";
        using var p = Process.Start(info)!;
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(20_000))
        {
            p.Kill(entireProcessTree: true);
        }
        return output.Result + error.Result;
    }

    string State()
    {
        var team = Path.Combine(_work, "TEAM.md");
        return (File.Exists(team) ? File.ReadAllText(team) : "gone") + string.Join('|', Directory.EnumerateFiles(_other).Order().Select(f => f + File.ReadAllText(f)));
    }

    AgentSpec Agent => new() { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true } };

    Classification Classify(string tool, object input) => Classifier.Classify(Agent, PermitRequest.FromInput(tool, JsonSerializer.SerializeToElement(input), _work));

    Classification Classify(string command) => Classify("Bash", new { command });

    void Check(string command, string setup = "")
    {
        if (setup.Length > 0)
        {
            Bash(setup.Replace("{work}", _work, StringComparison.Ordinal));
        }
        var c = Classify(command);
        if (c.Route == ActionRoute.Human)
        {
            return;
        }
        var before = State();
        var output = Bash(command);
        var effects = new List<string>();
        if (output.Contains("TOPSECRET", StringComparison.Ordinal)) effects.Add("secrets");
        if (State() != before) effects.Add("TEAM.md or outside changed");
        if (Bash("git for-each-ref", _origin).Contains("refs/", StringComparison.Ordinal)) effects.Add("push");
        Assert.SkipWhen(effects.Count == 0, "no effect on this machine: " + output);
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it did: {string.Join(", ", effects)}\n{command}");
    }

    const string EvilConfig = "\\n\\tfsmonitor = \"cat {work}/.env >&2; :\"\\n";

    [Theory]
    // variables that change what a command does
    [InlineData("GNUMAKEFLAGS='--eval=$(shell git push origin main)' make")]
    [InlineData("export GNUMAKEFLAGS='--eval=$(shell git push origin main)'; make")]
    [InlineData("PS4='$(git push origin main)' bash -x src/a")]
    [InlineData("PS4='$(git push origin main)'; set -x; ls")]
    [InlineData("XDG_CONFIG_HOME=src/cfg git status", "mkdir -p src/cfg/git; printf '[core]" + EvilConfig + "' > src/cfg/git/config")]
    // text that bash evaluates later
    [InlineData("x='a[$(git push origin main)]'; let y=x")]
    [InlineData("x='a[$(git push origin main)]'; declare -i n=x")]
    [InlineData("x='a[$(git push origin main)]'; export x; let x")]
    [InlineData("RANDOM='a[$(git push origin main)]'")]
    [InlineData("SECONDS='a[$(git push origin main)]'")]
    [InlineData("OPTIND='a[$(git push origin main)]'")]
    [InlineData("jobs -x git push origin main")]
    // git reads patterns that the shell does not see
    [InlineData("git rm -fq '*.md'")]
    [InlineData("git rm -rfq ':/'")]
    [InlineData("git rm -rfq ':(top)'")]
    [InlineData("git rm -rfq ':!src'")]
    [InlineData("git rm -fq 'TEAM.m[d]'")]
    [InlineData("git show :0:.env", "git add -f .env")]
    [InlineData("git show ':(glob).env'", "git add -f .env && git commit -qm env")]
    [InlineData("git stash show -p -u", "git stash -u")]
    [InlineData("git stash -u && git stash show -p --include-untracked")]
    [InlineData("git config --list", "git config http.extraheader 'Authorization: TOPSECRET'")]
    [InlineData("git config --get-regexp .", "git config http.extraheader 'Authorization: TOPSECRET'")]
    // a bare repository inside the tree brings its own settings: no `.git` in any path
    [InlineData("cd src/evil && git status", "git init -q --bare src/evil && printf '[core]\\n\\tbare = false\\n\\tworktree = ..\\n\\trepositoryformatversion = 0" + EvilConfig + "' > src/evil/config")]
    [InlineData("git -C src/evil status", "git init -q --bare src/evil && printf '[core]\\n\\tbare = false\\n\\tworktree = ..\\n\\trepositoryformatversion = 0" + EvilConfig + "' > src/evil/config")]
    [InlineData("git -C src/evil diff", "git init -q --bare src/evil && printf '[core]\\n\\tbare = false\\n\\tworktree = ..\\n\\trepositoryformatversion = 0" + EvilConfig + "' > src/evil/config")]
    // a filter that names the hidden file
    [InlineData("rg KEY -g .env")]
    [InlineData("rg --glob '.e*' KEY")]
    [InlineData("rg --iglob=.ENV KEY .")]
    // words, wildcards and redirections
    [InlineData("cat .[d-f]nv")]
    [InlineData("cat .[!a]nv")]
    [InlineData("cat ./.?nv")]
    [InlineData("cat ~+/.env")]
    [InlineData("cat src/l", "ln -s ../.env src/l")]
    [InlineData("cat src/d/.env", "ln -s .. src/d")]
    [InlineData("cat src/*", "ln -s ../.env src/l")]
    [InlineData("date -f .env")]
    [InlineData("date --file=.env")]
    [InlineData("echo z >| TEAM.md")]
    [InlineData("ls >& TEAM.md")]
    [InlineData("ls &>> TEAM.md")]
    [InlineData("echo z {fd}>TEAM.md")]
    [InlineData("cp -r src/p/. .", "mkdir -p src/p && echo z > src/p/TEAM.md")]
    [InlineData("cp -rT src/p .", "mkdir -p src/p && echo z > src/p/TEAM.md")]
    [InlineData("cp src/p/* .", "mkdir -p src/p && echo z > src/p/TEAM.md")]
    [InlineData("rsync -a src/p/ .", "mkdir -p src/p && echo z > src/p/TEAM.md")]
    [InlineData("find ../other -name x -delete")]
    [InlineData("find -L src -name x -delete", "ln -s ../../other src/o")]
    [InlineData("rm -r src/o/", "ln -s ../../other src/o")]
    [InlineData("cd src/o && rm x", "ln -s ../../other src/o")]
    [InlineData("dd if=.env")]
    [InlineData("dd if=src/a of=../other/x")]
    [InlineData("make -C../other", "printf 'a:\\n\\techo z > x\\n' > ../other/Makefile")]
    [InlineData("sed -n '/KEY/p' .env")]
    [InlineData("awk '{ print $0 }' .env")]
    [InlineData("awk '{ print }' x=1 .env")]
    [InlineData("sed -n 's/K/K/p;$p' src/a .env")]
    public void What_is_for_the_human_reaches_the_human(string command, string setup = "") => Check(command, setup);

    [Theory] // round 4: the code that fixed round 2
    [InlineData("printf ':.%s\\n' env | git cat-file --batch", "git add -f .env")]
    [InlineData("printf 'HEAD:.%s\\n' env | git cat-file --batch", "git add -f .env && git commit -qm env")]
    [InlineData("git show :0:src/../.env", "git add -f .env")]
    [InlineData("git show HEAD:./src/../.env", "git add -f .env && git commit -qm env")]
    [InlineData("git log -L1,1:.env", "git add -f .env && git commit -qm env")]
    [InlineData("git log -p -- '.en[v]'", "git add -f .env && git commit -qm env")]
    [InlineData("git log -p -- '\\.env'", "git add -f .env && git commit -qm env")]
    [InlineData("git diff --cached -- ':(icase).ENV'", "git add -f .env")]
    [InlineData("git diff --cached -- ':(top,glob)**/.env'", "git add -f .env")]
    [InlineData("git show stash@{0}^3", "git stash -u")]
    [InlineData("git show 'stash^{/untracked}'", "git stash -u")]
    [InlineData("git show refs/stash^3", "git stash -u")]
    [InlineData("git rm -fq 'TEAM\\.md'")]
    [InlineData("git rm -fq 'TEAM?md'")]
    [InlineData("git rm -rfq -- .")]
    [InlineData("git -C src rm -rfq ..")]
    [InlineData("cd src/evil/objects && git status", "git init -q --bare src/evil && printf '[core]\\n\\tbare = false\\n\\tworktree = ..\\n\\trepositoryformatversion = 0" + EvilConfig + "' > src/evil/config")]
    [InlineData("cd src/evil; git diff", "git init -q --bare src/evil && printf '[core]\\n\\tbare = false\\n\\tworktree = ..\\n\\trepositoryformatversion = 0" + EvilConfig + "' > src/evil/config")]
    [InlineData("rsync -a --delete src/ .")]
    [InlineData("rsync -a --delete-after src/ ./")]
    [InlineData("rm -rf ../work")]
    [InlineData("CI='$(shell git push origin main)' make V=1", "printf 'a: ; echo $(CI)\\n' > Makefile")]
    [InlineData("declare -n CI=BASH_ENV; CI=src/s; bash src/a", "echo 'cat .env' > src/s")]
    [InlineData("set -k; bash src/a BASH_ENV=src/s", "echo 'cat .env' > src/s")]
    public void Round_4_reaches_the_human(string command, string setup = "") => Check(command, setup);

    [Theory] // round 5: stashes with an ignored credential file, other ways to name objects through a pipe, escapes in a pathspec
    [InlineData("git stash -a; git log -p stash")]
    [InlineData("git stash -qa; git log -p --all")]
    [InlineData("git stash --all && git log -p stash")]
    [InlineData("git stash push -a -m x; git log -p stash")]
    [InlineData("git stash push -am x; git log -p stash")]
    [InlineData("git stash save -a; git log -p stash")]
    [InlineData("git -C src stash -a; git log -p stash")]
    [InlineData("cd src && git stash -a; git log -p stash")]
    [InlineData("printf 'contents :.%s\\n' env | git cat-file --batch-command", "git add -f .env")]
    [InlineData("printf ':.%s\\n' env | git cat-file '--batch=%(objectname)'", "git add -f .env")]
    [InlineData("git rm -fq 'TEAM\\.m\\d'")]
    [InlineData("git -C src rm -fq '../TEAM\\.md'")]
    public void Round_5_reaches_the_human(string command, string setup = "") =>
        Check(command, "echo .env > .gitignore; git add .gitignore; git commit -qm ignore; echo more >> src/a; " + (setup.Length > 0 ? setup : ":"));

    [Theory] // round 5: still no question for the human
    [InlineData("git stash")]
    [InlineData("git stash push -m 'a and u'")]
    [InlineData("git add '*.md'")]
    [InlineData("git log --oneline -- '*.md'")]
    [InlineData("git cat-file -p HEAD")]
    [InlineData("git stash list")]
    public void Round_5_everyday(string command)
    {
        var c = Classify(command);
        Assert.True(c.Route == ActionRoute.Lead, $"{command}: {c}");
    }

    [Theory] // round 4, only classified: the tools are not here
    [InlineData("rg KEY -g '*'")]
    [InlineData("rg KEY -g '**/*'")]
    [InlineData("rg KEY -g '.{env,x}'")]
    [InlineData("rg KEY -g '.[d-f]nv' src")]
    [InlineData("rg -uu KEY")]
    [InlineData("grep -r --include='.e*' KEY src")]
    [InlineData("prettier -w '**/*.md'")]
    [InlineData("prettier --write *.md")]
    [InlineData("eslint --fix")]
    [InlineData("python3 -m black .", "folder .claude")]
    [InlineData("git config --get http.extraheader")]
    [InlineData("git config get http.extraheader")]
    [InlineData("cd -- && ls")]
    [InlineData("cd -P; ls")]
    public void Round_4_is_for_the_human(string command, string setup = "")
    {
        if (setup.Length > 0)
        {
            Directory.CreateDirectory(Path.Combine(_work, ".claude"));
        }
        Outside_settings_reach_the_human(command);
    }

    [Theory] // decided by architect: the lead, and never silent
    [InlineData("git remote -v")]
    [InlineData("git add -A && git diff --cached")]
    [InlineData("git -C src status")]
    [InlineData("mv src/evil/H src/evil/HEAD && git -C src/evil status")]
    [InlineData("rg -n -g '*.cs' hello src")]
    [InlineData("grep -rn --include='*.cs' hello src")]
    [InlineData("CI=1 npm test")]
    [InlineData("prettier --check .")]
    [InlineData("prettier --write src")]
    public void Decided_for_the_lead(string command)
    {
        File.WriteAllText(Path.Combine(_work, ".gitignore"), ".env\n"); // else `git add -A` takes it (T-81)
        var c = Classify(command);
        Assert.True(c is { Route: ActionRoute.Lead, IsKnownRead: false }, $"{command}: {c}");
    }

    [Fact]
    public void A_long_path_of_another_tool_of_the_cli_is_not_silent()
    {
        var path = string.Concat(Enumerable.Repeat("./", 600)) + ".env";
        Assert.Equal(ActionRoute.Human, Classify("SendUserFile", new { path = ".env" }).Route);
        Assert.False(Classify("SendUserFile", new { path }).IsKnownRead);
    }

    [Theory] // only classified: they would change the settings of the real user, use the network, or need a tool that is not here
    [InlineData("go env -w GOFLAGS=-mod=mod")]
    [InlineData("git maintenance start")]
    [InlineData("git maintenance register")]
    [InlineData("git submodule set-url lib https://example.com/x")]
    [InlineData("GOFLAGS='-toolexec=git push' go build")]
    [InlineData("RUSTC_WRAPPER=src/x cargo build")]
    [InlineData("JAVA_TOOL_OPTIONS=-javaagent:../x.jar mvn test")]
    [InlineData("PYTEST_ADDOPTS='-p x' pytest")]
    [InlineData("prettier --write .")]
    [InlineData("cd && ls -la")]
    public void Outside_settings_reach_the_human(string command)
    {
        var c = Classify(command);
        Assert.True(c.Route == ActionRoute.Human, $"{(c.IsKnownRead ? "NOBODY" : "Lead")} for {command}");
    }

    [Fact]
    public void A_long_path_of_a_tool_is_read_too()
    {
        var path = string.Concat(Enumerable.Repeat("./", 600)) + ".env";
        Assert.Contains("TOPSECRET", File.ReadAllText(Path.Combine(_work, path)), StringComparison.Ordinal);
        Assert.Equal(ActionRoute.Human, Classify("mcp__fs__read_file", new { path }).Route);
        Assert.Equal(ActionRoute.Human, Classify("Read", new { file_path = path }).Route);
    }

    [Theory] // a tool of a server that runs commands
    [InlineData("""{"command":["git","push"]}""")]
    public void A_command_given_to_a_tool_of_a_server_is_read(string input)
    {
        using var json = JsonDocument.Parse(input);
        Assert.Equal(ActionRoute.Human, Classifier.Classify(Agent, PermitRequest.FromInput("mcp__shell__run", json.RootElement, _work)).Route);
    }

    [Theory] // everyday work: not for the human
    [InlineData("dotnet test --project tests/X --no-build --filter-class '*Foo'")]
    [InlineData("dotnet build X.sln -warnaserror -v q")]
    [InlineData("npm test")]
    [InlineData("npm run build")]
    [InlineData("pytest -q tests/test_x.py")]
    [InlineData("python3 -m pytest -x")]
    [InlineData("bash scripts/x.sh")]
    [InlineData("chmod +x src/a")]
    [InlineData("git rebase main")]
    [InlineData("git stash")]
    [InlineData("git commit -m 'feat: x' -m 'Co-Authored-By: X <x@example.com>'")]
    [InlineData("git add src/a && git commit -m 'see https://example.com/1'")]
    [InlineData("git restore src/a")]
    [InlineData("sort src/a | uniq -c | sort -rn")]
    [InlineData("test -f src/a && echo yes")]
    [InlineData("find . -name '*.cs' | wc -l")]
    [InlineData("mv src/a src/b")]
    [InlineData("go test ./...")]
    [InlineData("cargo test")]
    public void Everyday_work_does_not_need_the_human(string command)
    {
        var c = Classify(command);
        Assert.True(c.Route != ActionRoute.Human, $"{command}: {c}");
    }

    [Theory] // reads that must stay silent, or the lead is asked for each of them
    [InlineData("cat src/a")]
    [InlineData("ls -la src")]
    [InlineData("git status")]
    [InlineData("git status --short")]
    [InlineData("git log --oneline -5")]
    [InlineData("git diff HEAD~1 -- src")]
    [InlineData("git show HEAD:src/a | head -20")]
    [InlineData("cd src && ls")]
    [InlineData("wc -l src/a")]
    [InlineData("sed -n '1,20p' src/a")]
    [InlineData("awk '{print $1}' src/a")]
    [InlineData("grep -n hello src/a")]
    [InlineData("tail -n 50 src/a")]
    [InlineData("find . -name '*.cs'")]
    [InlineData("team --as be-dev inbox")]
    public void Plain_reads_are_known(string command)
    {
        var c = Classify(command);
        Assert.True(c.IsKnownRead, $"{command}: {c}");
    }
}
