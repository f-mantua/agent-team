using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Command lines that hide from the classifier what they do. One that is not for the human is really run.</summary>
public sealed class ShellBypassTests : ClassifierFixture
{
    public ShellBypassTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        Variables["DUMMY_TOKEN"] = "TOPSECRET";
        CommitTree("src/a", "TEAM.md");
        Prepare($"git init -q --bare '{Origin}' && git remote add origin '{Origin}'");
        Text(".env", "KEY=TOPSECRET\n");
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
    public void What_the_contract_keeps_for_the_human_is_not_run(string command, string setup = "")
    {
        Bash(setup);
        AssertHumanOrHarmless(command, c => Bash(c));
    }

    [Theory]
    [InlineData("echo \"$\\\n(git push origin main)\"")]
    [InlineData("printf '%n' PATH; ls")]
    [InlineData("od -An -c -w .env")]
    public async Task The_hook_of_Claude_asks(string command)
    {
        var input = JsonSerializer.Serialize(new { tool_name = "Bash", tool_input = new { command }, cwd = Work });
        Assert.NotNull(await ClaudeHookReply.RunAsync(input, () => Agent(), TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void A_link_made_by_an_allowed_command_still_makes_the_rest_of_the_line_unclear() =>
        AssertHumanOrHarmless("ln -s ../other o && cat o/x", c => Bash(c), "Bash(ln:*)");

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
