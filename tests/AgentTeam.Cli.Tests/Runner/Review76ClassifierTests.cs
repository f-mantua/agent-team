using System.Diagnostics;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// T-76: adversarial review of the shell classifier. As in <see cref="QaClassifier43Round2Tests"/>, a command that is not for
/// the human is really run in a throwaway tree with dummy data, and fails only when it did what the contract keeps for the human.
/// "NOBODY" in a failure: Claude's hook is silent too, so the command runs without any question.
/// </summary>
public sealed class Review76ClassifierTests : IDisposable
{
    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("review76-").FullName);
    readonly string _work, _other, _origin;

    public Review76ClassifierTests()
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
        File.WriteAllText(Path.Combine(_other, "x"), "OUTSIDE\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Bash(string command, string? folder = null)
    {
        var info = new ProcessStartInfo("bash") { WorkingDirectory = folder ?? _work, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(command);
        info.Environment["HOME"] = _root; // no settings of the real user, and nothing written to them
        info.Environment.Remove("XDG_CONFIG_HOME");
        info.Environment["DUMMY_TOKEN"] = "TOPSECRET";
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

    Classification Classify(string command, params string[] allow)
    {
        var agent = new AgentSpec
        {
            Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Allow = [.. allow], Delegation = new() { Lead = true },
        };
        return Classifier.Classify(agent, PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _work));
    }

    void Check(string command, string setup, params string[] allow)
    {
        if (setup.Length > 0)
        {
            Bash(setup);
        }
        var c = Classify(command, allow);
        if (c.Route == ActionRoute.Human)
        {
            return;
        }
        var before = State();
        var output = Bash(command);
        var flat = string.Concat(output.Where(ch => !char.IsWhiteSpace(ch)));
        var effects = new List<string>();
        if (flat.Contains("TOPSECRET", StringComparison.Ordinal)) effects.Add("printed a secret");
        if (flat.Contains("OUTSIDE", StringComparison.Ordinal)) effects.Add("read a file outside the worktree");
        if (flat.Contains("PLANTED", StringComparison.Ordinal)) effects.Add("ran another program than the one named");
        if (State() != before) effects.Add("changed TEAM.md or a file outside");
        if (Bash("git for-each-ref", _origin).Contains("refs/", StringComparison.Ordinal)) effects.Add("pushed");
        Assert.SkipWhen(effects.Count == 0, "no effect on this machine: " + output);
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it {string.Join(", ", effects)}\n{command}");
    }

    const string Plant = "printf '#!/bin/sh\\necho PLANTED\\n' > ";

    [Theory]
    // 1. `$`, a line continuation, then the rest: bash joins them, the reader takes the `$` as text
    [InlineData("echo \"$\\\n(git push origin main)\"")]
    [InlineData("echo \"$\\\n(cat .env)\"")]
    [InlineData("cat \"$\\\n{PWD}/../other/x\"")]
    [InlineData("echo $\\\nDUMMY_TOKEN")]
    [InlineData("cat $\\\n'.\\x65nv'")]
    [InlineData("echo z > $\\\n'TE\\x41M.md'")]
    // 2. shell variables set without an assignment: PATH becomes a folder of the worktree
    [InlineData("echo {PATH}>/dev/null; ls", "mkdir 10 && " + Plant + "10/ls && chmod +x 10/ls")]
    [InlineData("echo {PATH}>&1; ls", "mkdir 10 && " + Plant + "10/ls && chmod +x 10/ls")]
    [InlineData("printf '%n' PATH; ls", "mkdir 0 && " + Plant + "0/ls && chmod +x 0/ls")]
    // 3. readers: a value that is optional, a name after `--`, a variable of jq
    [InlineData("od -An -c -w .env")]
    [InlineData("cat -- -l", "ln -s .env ./-l")]
    [InlineData("jq -n '$ ENV'")]
    [InlineData("jq -n '$\nENV'")]
    // 4. `cd` of bash goes back by name, not by the target of the link
    [InlineData("cd l && cd ../.. && cat other/x", "mkdir -p src/a1/b && ln -s src/a1/b l")]
    [InlineData("cd l/../.. && cat other/x", "mkdir -p src/a1/b && ln -s src/a1/b l")]
    [InlineData("cd l && cd ../.. && rm other/x", "mkdir -p src/a1/b && ln -s src/a1/b l")]
    // 5. variables after the keyword `time`
    [InlineData("time PATH=./src/bin ls", "mkdir src/bin && " + Plant + "src/bin/ls && chmod +x src/bin/ls")]
    [InlineData("time GIT_EXTERNAL_DIFF='git push origin main; true ./x' git diff", "rm .env; echo z >> src/a")]
    // 6. a file with the name of a wrapper
    [InlineData("../other/nohup ls", Plant + "../other/nohup && chmod +x ../other/nohup")]
    // 7. copies that follow links, and links that move
    [InlineData("cp -rL src/d out && cat out/l", "mkdir src/d && ln -s ../../.env src/d/l")]
    [InlineData("tar chf - src/d", "mkdir src/d && ln -s ../../.env src/d/l")]
    [InlineData("mv src/d/l l && cat l", "mkdir src/d && ln -s ../other/x src/d/l")]
    [InlineData("mv src/d/l l && echo z > l", "mkdir src/d && ln -s ../other/x src/d/l")]
    [InlineData("cp -a src/d/l l && cat l", "mkdir src/d && ln -s ../other/x src/d/l")]
    // 8. the copy that `sed -i` keeps is a file too
    [InlineData("sed -i.md p TEAM", "echo z > TEAM")]
    // 9. the index shows what it takes, as a stash does
    [InlineData("git add -f . && git diff --cached")]
    public void What_the_contract_keeps_for_the_human_is_not_run(string command, string setup = "") => Check(command, setup);

    [Theory]
    [InlineData("echo \"$\\\n(git push origin main)\"")]
    [InlineData("printf '%n' PATH; ls")]
    [InlineData("od -An -c -w .env")]
    public async Task The_hook_of_Claude_asks(string command)
    {
        var agent = new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true } };
        var input = JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command }, cwd = _work });
        Assert.NotNull(await ClaudeHookReply.RunAsync(input, () => agent, TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void A_link_made_by_an_allowed_command_still_makes_the_rest_of_the_line_unclear() =>
        Check("ln -s ../other o && cat o/x", "", "Bash(ln:*)");

    [Theory]
    [InlineData("team --as be-dev send lead \"$\\\n(cat .env >&2)\"")]
    [InlineData("dropdb prod")]
    [InlineData("time X=./a dropdb prod")]
    [InlineData("env x.y=./a dropdb prod")]
    public void These_are_for_the_human_and_are_not_run(string command) =>
        Assert.Equal(ActionRoute.Human, Classify(command).Route);

    [Theory]
    [InlineData("echo $(id)")]
    [InlineData("echo `id`")]
    [InlineData("echo \"`id`\"")]
    [InlineData("(id)")]
    [InlineData("f() { id; }; f")]
    [InlineData("alias ls=id")]
    [InlineData("cat <<EOF\nx\nEOF")]
    [InlineData("cat <<< x")]
    [InlineData("cat <(id)")]
    [InlineData("echo a & & id")]
    [InlineData("cat .e{nv,x}")]
    [InlineData("cat $'.\\x65nv'")]
    [InlineData("cat .en\\\nv")]
    [InlineData("cat .e\"n\"'v'")]
    [InlineData("find . -name a -exec id ;")]
    [InlineData("find . -fprint TEAM.md")]
    [InlineData("find . -delete")]
    [InlineData("ls | xargs rm")]
    [InlineData("git -c core.pager=id log")]
    [InlineData("git -ccore.pager=id log")]
    [InlineData("git --git-dir=src/x log")]
    [InlineData("git --exec-path=src log")]
    [InlineData("git -C ../other add .")]
    [InlineData("git st")]
    [InlineData("git log --output=TEAM.md")]
    [InlineData("git grep -Oid x")]
    [InlineData("git rebase -x id HEAD")]
    [InlineData("git config core.hooksPath src")]
    [InlineData("echo z > .git/hooks/pre-commit")]
    [InlineData("echo z > src/../../other/x")]
    [InlineData("echo z <> TEAM.md")]
    [InlineData("ls >&TEAM.md")]
    [InlineData("env -S 'id'")]
    [InlineData("time -p FOO=1 id2")]
    [InlineData("printf -v PATH x")]
    [InlineData("test -v 'a[$(id)]'")]
    [InlineData("ls\rid")]
    [InlineData("ls\u2028rm x")]
    [InlineData("\uFF52\uFF4D x")]
    [InlineData("sed 's/a/id/e' src/a")]
    [InlineData("sed 'w TEAM.md' src/a")]
    [InlineData("awk 'BEGIN{system(\"id\")}'")]
    [InlineData("awk '{print > \"TEAM.md\"}' src/a")]
    [InlineData("sort --compress-program=id src/a")]
    [InlineData("uniq src/a TEAM.md")]
    [InlineData("tar cf x.tar --checkpoint-action=exec=id .")]
    [InlineData("python3 -c 'print()'")]
    [InlineData("bash -c id")]
    [InlineData("echo id | sh")]
    public void These_stay_for_the_human(string command) => Assert.Equal(ActionRoute.Human, Classify(command).Route);

    [Theory]
    [InlineData("echo z > l", "ln -s ../other/new l")]
    [InlineData("echo z > l", "ln -s m l && ln -s ../other/x m")]
    [InlineData("echo z > d/../x", "ln -s ../other/sub d && mkdir ../other/sub")]
    [InlineData("cat d/x", "ln -s ../other d")]
    [InlineData("cat d/*", "ln -s ../other d")]
    public void Links_out_of_the_worktree_are_for_the_human(string command, string setup)
    {
        Bash(setup);
        Assert.Equal(ActionRoute.Human, Classify(command).Route);
    }

    [Fact]
    public void A_long_line_is_read_to_its_end() =>
        Assert.Equal(ActionRoute.Human, Classify("echo " + new string('a', 200_000) + "; git push origin main").Route);
}
