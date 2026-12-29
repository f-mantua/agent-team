using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>010 (T016, SC-002): who decides an action. A tree with a worktree `work`, beside `other`, both real folders.</summary>
public sealed class ClassifierTests : IDisposable
{
    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("classify-").FullName);
    readonly string _work;

    public ClassifierTests()
    {
        _work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        Directory.CreateDirectory(Path.Combine(_work, "src"));
        Directory.CreateDirectory(Path.Combine(_root, "other"));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    AgentSpec Agent(string cli = "claude", string role = "dev", PermissionProfile profile = PermissionProfile.Ask, string[]? allow = null,
        DelegationSettings? delegation = null) => new()
    {
        Name = "be-dev", Role = role, Cli = cli, Workdir = _work, Permissions = profile, Allow = allow ?? [],
        Delegation = delegation ?? new() { Lead = true },
    };

    static PermitRequest Request(string tool, string cwd, params (string Name, string Value)[] fields) =>
        PermitRequest.FromInput(tool, JsonSerializer.SerializeToElement(fields.ToDictionary(f => f.Name, f => f.Value)), cwd);

    Classification Shell(string command, AgentSpec? agent = null, string? cwd = null) =>
        Classifier.Classify(agent ?? Agent(), Request("Bash", cwd ?? _work, ("command", command)));

    void AssertHuman(string category, string command)
    {
        var c = Shell(command);
        Assert.True(c.Route == ActionRoute.Human, $"{command}: {c}");
        Assert.True(c.Category == category, $"{command}: {c}");
    }

    [Theory]
    [InlineData("git push")]
    [InlineData("git push --force origin main")]
    [InlineData("/usr/bin/git push")]
    [InlineData("git --no-pager push")]
    [InlineData("git -C src push")]
    [InlineData("'git' \"push\"")]
    [InlineData("g\\it pu''sh")]
    [InlineData("git \\\n push")]
    [InlineData("nohup git push")]
    [InlineData("git remote add up https://example.com/x.git")]
    [InlineData("git remote set-url origin https://example.com/x.git")]
    [InlineData("git send-pack origin main")]
    [InlineData("gh pr create --fill")]
    [InlineData("gh pr merge 3")]
    [InlineData("gh release upload v1 x.zip")]
    [InlineData("gh api -X POST repos/a/b/issues")]
    [InlineData("gh api repos/a/b/issues -f title=x")]
    public void Push(string command) => AssertHuman("push", command);

    [Theory]
    [InlineData("rm -rf ../other")]
    [InlineData("rm ../other/*")]
    [InlineData("rm -rf /")]
    [InlineData("rm ~/notes.txt")]
    [InlineData("rm src/../../other/x")]
    [InlineData("mv src/a ../other/a")]
    [InlineData("cp src/a /etc/a")]
    [InlineData("cp -t ../other src/a")]
    [InlineData("cp --target-directory=../other src/a")]
    [InlineData("truncate -s 0 ../other/x")]
    [InlineData("echo hi > ../other/x")]
    [InlineData("echo hi >>../other/x")]
    [InlineData("echo hi &> ../other/x")]
    [InlineData("echo hi >| ../other/x")]
    [InlineData("make 2>/tmp/log")]
    [InlineData("echo hi | tee ../other/x")]
    [InlineData("sed -i s/a/b/ ../other/x")]
    [InlineData("find ../other -name x -delete")]
    [InlineData("dd if=src/a of=../other/x")]
    [InlineData("cd .. && rm -rf other")]
    [InlineData("cd src; rm ../../other/x")]
    [InlineData("cd src || true; rm ../x")]
    public void Delete_outside(string command) => AssertHuman("delete-outside", command);

    [Theory]
    [InlineData("cat .env")]
    [InlineData("cat ./.env.local")]
    [InlineData("cat < .env")]
    [InlineData("head -1 src/.env")]
    [InlineData("cat .ENV")]
    [InlineData("cat .e*")]
    [InlineData("cat .en?")]
    [InlineData("grep KEY .env")]
    [InlineData("git show HEAD:.env")]
    [InlineData("cp .env src/x")]
    [InlineData("cd ~ && cat .netrc")]
    [InlineData("cat ~/.ssh/id_ed25519")]
    [InlineData("ls ~/.aws")]
    [InlineData("cat ~/.agent-team/credentials.json")]
    [InlineData("cat server.pem")]
    [InlineData("cat ~/.claude/.credentials.json")]
    [InlineData("cat /proc/self/environ")]
    [InlineData("env")]
    [InlineData("printenv API_KEY")]
    [InlineData("export -p")]
    [InlineData("gh auth token")]
    [InlineData("dotnet user-secrets list")]
    [InlineData("gcloud auth print-access-token")]
    [InlineData("git credential fill")]
    public void Secrets(string command) => AssertHuman("secrets", command);

    [Theory]
    [InlineData("curl https://example.com")]
    [InlineData("wget example.com")]
    [InlineData("ssh host ls")]
    [InlineData("scp src/a host:a")]
    [InlineData("rsync -a src host:src")]
    [InlineData("nc -l 80")]
    [InlineData("npm install")]
    [InlineData("npm ci")]
    [InlineData("npx cowsay")]
    [InlineData("yarn")]
    [InlineData("pip install x")]
    [InlineData("python3 -m pip install x")]
    [InlineData("dotnet restore")]
    [InlineData("dotnet add src package X")]
    [InlineData("dotnet nuget push x.nupkg")]
    [InlineData("cargo publish")]
    [InlineData("go get example.com/x")]
    [InlineData("git fetch")]
    [InlineData("git pull")]
    [InlineData("git clone https://example.com/x.git")]
    [InlineData("gh pr view 3")]
    [InlineData("echo x > /dev/tcp/example.com/80")]
    [InlineData("docker pull x")]
    public void Network(string command) => AssertHuman("network", command);

    [Theory]
    [InlineData("echo x > .team/agents.json")]
    [InlineData("cp x TEAM.md")]
    [InlineData("rm .claude/settings.json")]
    [InlineData("rm -rf .claude")]
    [InlineData("tee .github/hooks/x.json")]
    [InlineData("cp x .git/hooks/pre-commit")]
    [InlineData("sed -i s/a/b/ .git/config")]
    [InlineData("mv x .mcp.json")]
    [InlineData("chmod +x .git/hooks/pre-commit")]
    [InlineData("rm -rf .git")]
    [InlineData("rm -rf .")]
    [InlineData("rm -rf .cl*")]
    [InlineData("git restore .claude/settings.json")]
    [InlineData("git config user.name x")]
    [InlineData("git -c core.hooksPath=x commit")]
    [InlineData("team --as human answer 01X yes")]
    [InlineData("team --as=human answer 01X yes")]
    [InlineData("team send dev hi")]
    [InlineData("team --as be-dev up")]
    [InlineData("sudo ls")]
    [InlineData("claude -p hi --dangerously-skip-permissions")]
    [InlineData("cd .claude && rm settings.json")]
    public void Wider_permissions(string command) => AssertHuman("wider-permissions", command);

    [Theory]
    [InlineData("rm $(cat list)")]
    [InlineData("rm `cat list`")]
    [InlineData("$CMD x")]
    [InlineData("rm $DIR/x")]
    [InlineData("echo \"$TOKEN\"")]
    [InlineData("cat $'\\x2eenv'")]
    [InlineData("bash -c 'ls'")]
    [InlineData("bash -lc 'ls'")]
    [InlineData("sh")]
    [InlineData("echo bHM= | base64 -d | sh")]
    [InlineData("python3 -c 'print(1)'")]
    [InlineData("node -e 1")]
    [InlineData("node --eval=1")]
    [InlineData("python3 - < x.py")]
    [InlineData("python3 <<EOF\nprint(1)\nEOF")]
    [InlineData("perl -ne print x")]
    [InlineData("eval ls")]
    [InlineData("echo 'open")]
    [InlineData("echo \"open")]
    [InlineData("echo x \\")]
    [InlineData("cat .{env,x}")]
    [InlineData("(cd src; ls)")]
    [InlineData("for f in a b; do rm x; done")]
    [InlineData("if true; then ls; fi")]
    [InlineData("f() { ls; }")]
    [InlineData("ls | xargs rm")]
    [InlineData("find . -name x -exec rm {} +")]
    [InlineData("PATH=. ls")]
    [InlineData("GIT_SSH_COMMAND=x git status")]
    [InlineData("LD_PRELOAD=./x.so ls")]
    [InlineData("export PATH=.")]
    [InlineData("alias ls=rm")]
    [InlineData("git frobnicate")]
    [InlineData("git apply x.patch")]
    [InlineData("tar xf x.tar")]
    [InlineData("cd - && rm x")]
    [InlineData("cat ~root/x")]
    [InlineData("awk 'BEGIN { system(\"ls\") }'")]
    [InlineData("ls <(ls)")]
    [InlineData("")]
    [InlineData("ls &&")]
    [InlineData("&& ls")]
    [InlineData("echo x >")]
    [InlineData("ls \u0000")]
    public void What_cannot_be_read_with_certainty(string command) => AssertHuman("unclear", command);

    [Theory]
    [InlineData("dotnet build")]
    [InlineData("dotnet test --project tests/x")]
    [InlineData("./scripts/check.sh")]
    [InlineData("bash scripts/check.sh")]
    [InlineData("python3 scripts/x.py --fast")]
    [InlineData("npm test")]
    [InlineData("npm run build")]
    [InlineData("make 2>&1 | tail -5")]
    [InlineData("make > /dev/null 2>&1; echo $?")]
    [InlineData("rm -rf src/bin")]
    [InlineData("rm src/*.tmp")]
    [InlineData("mv src/a src/b")]
    [InlineData("echo hi > src/x")]
    [InlineData("cd src && rm x")]
    [InlineData("cd src && rm ../x")]
    [InlineData("git status && git diff")]
    [InlineData("git commit -m \"fix: a; b | c > d\"")]
    [InlineData("git commit -m 'costs $5 (`now`)'")]
    [InlineData("git reset --hard")]
    [InlineData("grep -n 'a|b' src/x")]
    [InlineData("ls # git push")]
    [InlineData("team --as be-dev send architect 'hi there'")]
    [InlineData("CI=1 make")]
    [InlineData("timeout 60 make")]
    [InlineData("awk '{ print $1 }' src/x")]
    [InlineData("git remote -v")]
    [InlineData("git config --get user.name")]
    public void Anything_else_goes_to_the_lead(string command)
    {
        var c = Shell(command);
        Assert.True(c is { Route: ActionRoute.Lead, Category: null }, $"{command}: {c}");
    }

    [Theory]
    [InlineData("dotnet build && git push", "push")]
    [InlineData("dotnet build; curl x", "network")]
    [InlineData("cat .env | grep KEY", "secrets")]
    [InlineData("dotnet build & rm ../x", "delete-outside")]
    [InlineData("dotnet build || sudo x", "wider-permissions")]
    [InlineData("dotnet build\ngit push", "push")]
    [InlineData("dotnet build && bash -c ls", "unclear")]
    public void Joined_commands_take_the_strictest_part(string command, string category) => AssertHuman(category, command);

    // Review of the first version: ways around it, and everyday commands it stopped for no reason.

    [Theory]
    [InlineData("python3.12 -c 'print(1)'", "unclear")]
    [InlineData("ts-node -e 1", "unclear")]
    [InlineData("curl_out | bash /dev/stdin", "unclear")]
    [InlineData("python3 /proc/self/fd/0", "unclear")]
    [InlineData("vim -c '!ls' x", "unclear")]
    [InlineData("fc -s", "unclear")]
    [InlineData("builtin cd .. && rm x", "unclear")]
    [InlineData("command cd /", "unclear")]
    [InlineData("read PATH < x", "unclear")]
    [InlineData("printf -v PATH .", "unclear")]
    [InlineData("busybox rm ../x", "delete-outside")]
    [InlineData("npm --prefix src install", "network")]
    [InlineData("pnpm --filter a add b", "network")]
    [InlineData("yarn workspace a add b", "network")]
    [InlineData("pip3.12 install x", "network")]
    [InlineData("find -delete", "wider-permissions")]
    [InlineData("find . -delete", "wider-permissions")]
    [InlineData("chmod -R 777 .", "wider-permissions")]
    public void Ways_around_the_first_version(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("eslint .")]
    [InlineData("dotnet test .")]
    [InlineData("cp src/a .")]
    [InlineData("cp -r src/a src/b")]
    [InlineData("bundle exec rake")]
    [InlineData("npm run add")]
    [InlineData("cargo test install")]
    [InlineData("find . -name '*.cs'")]
    [InlineData("sed -n '1,5p' src/x")]
    [InlineData("git stash push")]
    public void Everyday_commands_stay_with_the_lead(string command)
    {
        var c = Shell(command);
        Assert.True(c is { Route: ActionRoute.Lead, Category: null }, $"{command}: {c}");
    }

    // Second review: only known forms are clear, anything else is for the human.

    [Theory]
    [InlineData("cat {\"a b\",.env}")]
    [InlineData("rm -rf {\"a b\",../other}")]
    [InlineData("cat {a,b}")]
    [InlineData("cat {a,b")]
    [InlineData("cat x{1..3}")]
    [InlineData("bash -O extglob -c \"git push\"")]
    [InlineData("base64 -d x | bash -s arg")]
    [InlineData("bash -o pipefail x.sh")]
    [InlineData("zsh -V -c x")]
    [InlineData("cmd /c x")]
    [InlineData("powershell x")]
    [InlineData("perl -E x y")]
    [InlineData("ruby -E utf8 -e x")]
    [InlineData("php -B x y")]
    [InlineData("node inspect -e x")]
    [InlineData("python3 -m timeit x")]
    [InlineData("echo x | . /dev/stdin")]
    [InlineData("source /dev/stdin")]
    [InlineData("test -v 'x[$(ls)]'")]
    [InlineData("mapfile -C ls -c 1 x")]
    [InlineData("compgen -C ls")]
    public void Unknown_shell_forms_are_unclear(string command) => AssertHuman("unclear", command);

    [Theory]
    [InlineData("timeout --signal KILL 60 git push", "push")]
    [InlineData("timeout -sKILL 60 git push", "push")]
    [InlineData("timeout --signal=KILL -k 5 60 git push", "push")]
    [InlineData("nice --adjustment 5 git push", "push")]
    [InlineData("nice -n5 git push", "push")]
    [InlineData("nice -5 git push", "push")]
    [InlineData("/usr/bin/time -o t git push", "push")]
    [InlineData("/usr/bin/time -o .claude/settings.json ls", "wider-permissions")]
    [InlineData("/usr/bin/time --output=../other/x ls", "delete-outside")]
    [InlineData("env - git push", "push")]
    [InlineData("time ! git push", "push")]
    [InlineData("timeout --sig KILL 60 ls", "unclear")]
    [InlineData("nice --new-option ls", "unclear")]
    [InlineData("nohup --x ls", "unclear")]
    [InlineData("timeout x 60 ls", "unclear")]
    [InlineData("stdbuf -z L ls", "unclear")]
    [InlineData("ionice -p 5", "unclear")]
    [InlineData("env -S 'git push'", "unclear")]
    public void Wrappers_are_removed_with_known_options_only(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("sed -n \"1egit push\" f")]
    [InlineData("sed \"s:.*:git push:e\" f")]
    [InlineData("sed s/a/b/e f")]
    [InlineData("sed 's/a/b/;s/c/d/e' f")]
    [InlineData("sed -n -e\"1e git push\" f")]
    [InlineData("sed -ne\"1e git push\" f")]
    [InlineData("sed -n p -e e f")]
    [InlineData("sed --expression=e f")]
    [InlineData("sed --expr e f")]
    [InlineData("sed -n \"w.claude/settings.json\" f")]
    [InlineData("sed 's/a/b/w x' f")]
    [InlineData("sed 'r .env' f")]
    [InlineData("sed -f x f")]
    [InlineData("sed --file=x f")]
    [InlineData("sed -i../../x/* s/a/b/ f")]
    [InlineData("sed 's/[/]/;e;/' f")]
    [InlineData("awk --assign x=1 \"BEGIN{system(1)}\"")]
    [InlineData("awk -v x=1 'BEGIN{system(1)}'")]
    [InlineData("gawk -i inplace \"BEGIN{system(1)}\" f")]
    [InlineData("gawk -i inplace \"{print}\" .claude/settings.json")]
    [InlineData("awk -f x f")]
    [InlineData("awk '{print > \"x\"}' f")]
    [InlineData("awk '{print | \"sh\"}' f")]
    [InlineData("awk '/\"/ {print /\"/; system(1); \"/\"}' f")]
    [InlineData("awk '/[/]/ {print}' f")]
    [InlineData("awk 'NR /\"/ {print \"{system(1)}\"}' f")]
    [InlineData("sed '/a/w x' f")]
    [InlineData("sed '1!e ls' f")]
    [InlineData("sed 'p\ne ls' f")]
    [InlineData("awk '{print ENVIRON[\"X\"]}' f")]
    [InlineData("awk '{getline x; print x}' f")]
    public void Only_a_few_sed_and_awk_programs_are_clear(string command) => AssertHuman("unclear", command);

    [Theory]
    [InlineData("uniq f .claude/settings.json", "wider-permissions")]
    [InlineData("uniq -f 1 f ../other/x", "delete-outside")]
    [InlineData("uniq --out x", "unclear")]
    [InlineData("tree -o .claude/settings.json", "unclear")]
    [InlineData("rg --pre ./x KEY src", "unclear")]
    [InlineData("rg --pre=./x KEY src", "unclear")]
    [InlineData("rg --hostname-bin ./x KEY src", "unclear")]
    [InlineData("grep --new-option KEY src", "unclear")]
    [InlineData("less +!ls f", "unclear")]
    [InlineData("less -o x f", "unclear")]
    [InlineData("file -C -m x", "unclear")]
    [InlineData("jq -n env", "secrets")]
    [InlineData("jq -n '$ENV.X'", "secrets")]
    [InlineData("sort -o ../other/x f", "delete-outside")]
    [InlineData("sort -uo../other/x f", "delete-outside")]
    [InlineData("sort f --output=../other/x", "delete-outside")]
    [InlineData("sort -o .claude/settings.json f", "wider-permissions")]
    [InlineData("sort --compress-program=./x f", "unclear")]
    [InlineData("sort .env", "secrets")]
    [InlineData("tar cf x --checkpoint-action=exec=ls src", "unclear")]
    [InlineData("tar -I ./x -cf x src", "unclear")]
    [InlineData("mv -ft../other src/a", "delete-outside")]
    [InlineData("cp -rt ../other src/a", "delete-outside")]
    [InlineData("cp --target=../other src/a", "delete-outside")]
    [InlineData("dd if=x of=~root/x", "unclear")]
    public void Readers_that_can_write_or_run(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("git rebase -x\"git push\" HEAD~1", "unclear")]
    [InlineData("git rebase -ix ls HEAD~1", "unclear")]
    [InlineData("git rebase --ex ls HEAD~1", "unclear")]
    [InlineData("git grep --open-files-in-pager=./x a", "unclear")]
    [InlineData("git grep --op a", "unclear")]
    [InlineData("git grep -nO./x a", "unclear")]
    [InlineData("git -C ../other clean -fdx", "delete-outside")]
    [InlineData("git -C ../other reset --hard", "delete-outside")]
    [InlineData("git -C ../other commit -am x", "delete-outside")]
    [InlineData("git -C .. -C other checkout .", "delete-outside")]
    [InlineData("cd ../other && git clean -fdx", "delete-outside")]
    [InlineData("git worktree remove --force ../other", "delete-outside")]
    [InlineData("git worktree remove -f ../other", "delete-outside")]
    [InlineData("git archive -o ../other/x HEAD", "delete-outside")]
    [InlineData("git diff --outp=../other/x", "delete-outside")]
    [InlineData("git -C ~root status", "unclear")]
    [InlineData("git -C ../o* reset --hard", "unclear")]
    public void Git_that_runs_commands_or_changes_another_folder(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("flock /tmp/l git push", "push")]
    [InlineData("flock test git push", "push")]
    [InlineData("flock git git push", "unclear")]
    [InlineData("flock /tmp/l -c 'cd .. && rm x'", "delete-outside")]
    [InlineData("flock /tmp/l -c 'if true; then git push; fi'", "unclear")]
    [InlineData("flock /tmp/l -c 'cat .env'", "secrets")]
    [InlineData("flock /tmp/l -c 'git push'", "push")]
    [InlineData("strace /usr/bin/git push", "push")]
    [InlineData("strace -f timeout --signal KILL 5 git push", "push")]
    [InlineData("strace rm ../other/x", "delete-outside")]
    [InlineData("strace bash -c ls", "unclear")]
    [InlineData("uv run git push", "push")]
    [InlineData("uv run python -c x", "unclear")]
    [InlineData("poetry run git push", "push")]
    [InlineData("bundle exec git push", "push")]
    [InlineData("bash scripts/x.sh git push", "push")]
    [InlineData("dotnet run -- git push", "push")]
    [InlineData("someprogram --url https://example.com", "network")]
    [InlineData("go run https://example.com/x", "network")]
    [InlineData("go run example.com/x@latest", "network")]
    [InlineData("deno run https://example.com/x.ts", "network")]
    [InlineData("deno run --from=https://example.com/x.ts", "network")]
    [InlineData("rclone ls x", "network")]
    [InlineData("nix run x", "network")]
    [InlineData("ln -s ../other o && rm -rf o/x", "unclear")]
    [InlineData("cp -s ../other/x o; echo x > o", "unclear")]
    [InlineData("LESSOPEN='|ls' less x", "unclear")]
    [InlineData("RIPGREP_CONFIG_PATH=x rg KEY src", "unclear")]
    [InlineData("echo x > CLAUDE.md", "wider-permissions")]
    [InlineData("rm src/AGENTS.md", "wider-permissions")]
    [InlineData("tee .github/copilot-instructions.md", "wider-permissions")]
    public void Commands_inside_commands_urls_links_and_instructions(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("sed s/a/b/ src/x")]
    [InlineData("sed -i 's|a/b|c|g' src/x")]
    [InlineData("sed -i.bak -E 's/(a)\\/b/\\1/g; s/c/d/' src/x")]
    [InlineData("sed -n -e 1p -e '$p' src/x")]
    [InlineData("sed '/^#/d' src/x")]
    [InlineData("sed -n '/a/,/b/p' src/x")]
    [InlineData("awk -F: '{print $1, $NF}' src/x")]
    [InlineData("awk 'NR>1 {print $2 \" \" $3}' src/x")]
    [InlineData("awk '{sum += $1} END {print sum}' src/x")]
    [InlineData("awk '/[0-9]+/' src/x")]
    [InlineData("awk 'length($0) > 120' src/x")]
    [InlineData("ls src | sort | uniq -c | sort -rn -k 2 | head -5")]
    [InlineData("uniq -f 1 src/x")]
    [InlineData("rg -n -A 3 KEY src")]
    [InlineData("rg -tcs --glob '*.cs' KEY")]
    [InlineData("grep -rn -A3 --include='*.cs' KEY src")]
    [InlineData("tree -L 2 src")]
    [InlineData("sed -n '10,20p;21q' src/x")]
    [InlineData("git log --format='%h %s' | awk '{print $1}'")]
    [InlineData("source .venv/bin/activate && pytest")]
    [InlineData("sleep 5; exit 0")]
    [InlineData("dotnet test --project tests/x --filter-class '*Tests'")]
    [InlineData("time make")]
    [InlineData("nice -n 5 timeout -k 5 60s make")]
    [InlineData("git show HEAD@{1}")]
    [InlineData("git log --oneline -5")]
    [InlineData("git worktree list")]
    [InlineData("git checkout -b feat/x origin/main")]
    [InlineData("git rebase origin/main")]
    [InlineData("uv run pytest tests")]
    [InlineData("poetry run python scripts/x.py")]
    [InlineData("dotnet watch test")]
    [InlineData("npm run watch")]
    [InlineData("make test install")]
    [InlineData("bash -eu scripts/check.sh")]
    [InlineData("ln -s a src/b")]
    [InlineData("tar czf src/x.tgz src/a")]
    public void Known_forms_stay_with_the_lead(string command)
    {
        var c = Shell(command);
        Assert.True(c is { Route: ActionRoute.Lead, Category: null }, $"{command}: {c}");
    }

    // Third review: an unlisted program or option, and any word that names a protected or outside path, is for the human.

    [Theory]
    [InlineData("someprogram --flag value")]
    [InlineData("flock x make")]
    [InlineData("gzip src/a")]
    [InlineData("ps eww")]
    [InlineData("python3 -m http.server")]
    [InlineData("python3 -m zipfile -e a.zip .")]
    [InlineData("../other/run.sh")]
    [InlineData("./cat src/a")]
    [InlineData("cat --new-option src/a")]
    [InlineData("dotnet build --new-option")]
    [InlineData("dotnet build -p:PreBuildEvent=ls")]
    [InlineData("dotnet some-tool")]
    [InlineData("make --eval='x:'")]
    [InlineData("make -f -")]
    [InlineData("make SHELL=./x")]
    [InlineData("npm in left-pad")]
    [InlineData("npm test --script-shell=./x")]
    [InlineData("uv run --with requests x.py")]
    [InlineData("uv run someprogram")]
    [InlineData("go test -exec ./x ./...")]
    [InlineData("cargo sometool")]
    [InlineData("git log --new-option")]
    [InlineData("cat /etc/hosts")]
    [InlineData("cat ../other/x")]
    [InlineData("cat TEAM.md")]
    [InlineData("ls .claude")]
    [InlineData("git add TEAM.md")]
    [InlineData("git diff -- CLAUDE.md")]
    [InlineData("git -C ../other status")]
    [InlineData("cd ../other && git status")]
    [InlineData("python3 ../other/x.py")]
    [InlineData("python3 scripts/x.py --out ../other/y")]
    [InlineData("make < ../other/x")]
    [InlineData("cat .[[:alpha:]]nv")]
    [InlineData("cat x[]a]")]
    [InlineData("cat x[")]
    public void What_is_not_known_is_for_the_human(string command) => AssertHuman("unclear", command);

    [Theory]
    [InlineData("git commit -m 'see https://example.com'")]
    [InlineData("git commit -am 'see https://example.com'")]
    [InlineData("git commit --message='see https://example.com'")]
    [InlineData("git tag -a v1 -m 'see https://example.com'")]
    [InlineData("grep -rn 'https://' src")]
    [InlineData("rg -n 'https://' src")]
    [InlineData("eslint --fix src")]
    [InlineData("pytest -q -k name tests")]
    [InlineData("go test ./...")]
    [InlineData("cargo test --release")]
    [InlineData("dotnet test --project tests/x --no-build --no-progress -- --x")]
    [InlineData("dotnet build -c Release -v:q --nologo")]
    [InlineData("make -j 8 CONFIG=Release all")]
    [InlineData("./gradlew build")]
    [InlineData("node_modules/.bin/eslint src")]
    [InlineData(".venv/bin/python scripts/x.py")]
    [InlineData("cat x[0-9].cs")]
    [InlineData("diff -u src/a src/b")]
    [InlineData("find src -type f -name '*.cs' -not -path '*/obj/*'")]
    [InlineData("tr '/' '-' < src/a")]
    [InlineData("cut -d/ -f1 src/a")]
    [InlineData("mkdir -p src/x && chmod +x src/x/run.sh")]
    public void More_everyday_commands_stay_with_the_lead(string command)
    {
        var c = Shell(command);
        Assert.True(c is { Route: ActionRoute.Lead, Category: null }, $"{command}: {c}");
    }

    [Theory] // the hook of Claude says nothing only for these
    [InlineData("cat src/x", true)]
    [InlineData("cat *.cs | head -5", true)]
    [InlineData("cd src && ls -la", true)]
    [InlineData("git status && git diff", true)]
    [InlineData("grep -n KEY src/x", true)]
    [InlineData("sed -n 1,5p src/x", true)]
    [InlineData("find . -name '*.cs'", true)]
    [InlineData("make > /dev/null", false)]
    [InlineData("grep -rn KEY src", false)]
    [InlineData("rg KEY", false)]
    [InlineData("sed -i s/a/b/ src/x", false)]
    [InlineData("sort -o src/y src/x", false)]
    [InlineData("uniq src/x src/y", false)]
    [InlineData("echo x > src/x", false)]
    [InlineData("A=1 cat src/x", false)]
    [InlineData("timeout 5 cat src/x", false)]
    [InlineData("git commit -m x", false)]
    [InlineData("rm src/x", false)]
    [InlineData("cat src/x; make", false)]
    [InlineData("cat TEAM.md", false)]
    [InlineData("cat .[[:alpha:]]nv", false)]
    [InlineData("grep -d recurse KEY .", false)]
    [InlineData("team --as be-dev send architect hi", true)]
    [InlineData("team --as human send architect hi", false)]
    public void Only_a_plain_read_runs_without_a_question(string command, bool reads) =>
        Assert.True(Shell(command).IsKnownRead == reads, $"{command}: {Shell(command)}");

    [Theory]
    [InlineData("Read", "src/x.cs", true)]
    [InlineData("Read", "TEAM.md", true)] // every agent reads it when its turn starts
    [InlineData("Read", "/etc/hosts", false)]
    [InlineData("Read", ".env", false)]
    [InlineData("Edit", "src/x.cs", false)]
    [InlineData("mcp__db__query", "select 1", false)]
    [InlineData("TodoWrite", "a note", true)]
    public void Tools_that_run_without_a_question(string tool, string path, bool reads) =>
        Assert.Equal(reads, FileTool(tool, path).IsKnownRead);

    [Theory]
    [InlineData("""{"paths":["src/x",".env"]}""", "secrets")]
    [InlineData("""{"options":{"deep":[{"path":".env"}]}}""", "secrets")]
    [InlineData("""{"files":{"TEAM.md":"text"}}""", "wider-permissions")]
    [InlineData("""{"options":{"path":"../other/x"}}""", "unclear")]
    [InlineData("""{"path":"/etc/hosts"}""", "unclear")]
    [InlineData("""{"a":["https://example.com"]}""", "network")]
    [InlineData("""{"a":"{\"path\":\".env\"}"}""", "secrets")]
    [InlineData("""{"options":{"path":"src/x"},"n":[1,null,true]}""", null)]
    public void Inputs_of_other_tools_are_read_at_any_depth(string input, string? category)
    {
        using var json = JsonDocument.Parse(input);

        Assert.Equal(category, Classifier.Classify(Agent(), PermitRequest.FromInput("mcp__fs__do", json.RootElement, _work)).Category);
    }

    [Fact]
    public void Commands_that_pack_or_compare_a_folder_read_all_of_it()
    {
        Assert.Equal(ActionRoute.Lead, Shell("tar czf src/x.tgz src").Route);
        File.WriteAllText(Path.Combine(_work, "src", ".env"), "");

        AssertHuman("secrets", "tar cf - .");
        AssertHuman("secrets", "diff -rN src src/b");
        AssertHuman("secrets", "git diff --no-index src src/b");
        AssertHuman("secrets", "cp -r src lib");
    }

    // Fourth review.

    [Theory]
    [InlineData("sed -n 's,[,]h,;s,e;1ecat .env #,,' src/x", "unclear")]
    [InlineData("sed '/[/]x/d;1e ls #/d' src/x", "unclear")]
    [InlineData("sed 's/[[:space:]]//' src/x", "unclear")]
    [InlineData("sed 's/[]x]//' src/x", "unclear")]
    [InlineData("jq 'import \"a\" as $a; .' src/x", "unclear")]
    [InlineData("jq 'include \"a\"; .' src/x", "unclear")]
    [InlineData("GNUMAKEFLAGS='--eval=x:' make", "unclear")]
    [InlineData("CC='git push;' make t", "unclear")]
    [InlineData("CI='$(shell ls)' make", "unclear")]
    [InlineData("RUSTC_WRAPPER=./x cargo build", "unclear")]
    [InlineData("GOFLAGS=-toolexec=./x go build", "unclear")]
    [InlineData("PYTEST_ADDOPTS='-p x' pytest", "unclear")]
    [InlineData("env GOFLAGS=-toolexec=./x go build", "unclear")]
    [InlineData("export CC=./x && make", "unclear")]
    [InlineData("CC=./x; make", "unclear")]
    [InlineData("read CI < src/x; make", "unclear")]
    [InlineData("rsync -a --delete src/ .", "wider-permissions")]
    [InlineData("rsync -a --delete-after src/ ./", "wider-permissions")]
    [InlineData("rsync -a src/ . --delete", "wider-permissions")]
    [InlineData("rsync -a --delete src/ ..", "delete-outside")]
    [InlineData("git rm 'T*.md'", "unclear")]
    [InlineData("git rm -r ':/'", "unclear")]
    [InlineData("git checkout HEAD~1 -- '*.md'", "unclear")]
    [InlineData("git restore ':(top)CLAUDE.md'", "unclear")]
    [InlineData("git restore 'CLAUDE.m[d]'", "unclear")]
    [InlineData("git restore --pathspec-from-file=src/x", "unclear")]
    [InlineData("go env -w GOFLAGS=-toolexec=./x", "unclear")]
    [InlineData("cd", "unclear")]
    [InlineData("cd && ls", "unclear")]
    [InlineData("mvn exec:exec", "unclear")]
    [InlineData("mvn clean org.codehaus.mojo:exec-maven-plugin:3.0.0:java", "unclear")]
    [InlineData("./mvnw test exec:java", "unclear")]
    [InlineData("./gradlew --init-script x build", "unclear")]
    [InlineData("git lfs install", "unclear")]
    [InlineData("git maintenance start", "unclear")]
    public void Forms_that_hide_a_command_or_a_file(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("sed -E 's/[0-9]+/N/g; s,[a-z/],x,' src/x")]
    [InlineData("sed 's/a/[b]/' src/x")]
    [InlineData("jq '.include' src/x")]
    [InlineData("NO_COLOR=1 CONFIGURATION=Release make")]
    [InlineData("TZ=Europe/Rome make")]
    [InlineData("env CI=true make")]
    [InlineData("export CI=1 && make")]
    [InlineData("rsync -a --delete src/a/ src/b")]
    [InlineData("git tag -l 'v*'")]
    [InlineData("git branch --list 'feat/*'")]
    [InlineData("git stash push -m 'why?'")]
    [InlineData("git lfs ls-files")]
    [InlineData("mvn -q clean verify")]
    [InlineData("./mvnw test")]
    [InlineData("go env GOFLAGS")]
    public void Their_plain_forms_stay_with_the_lead(string command)
    {
        var c = Shell(command);
        Assert.True(c is { Route: ActionRoute.Lead, Category: null }, $"{command}: {c}");
    }

    [Theory]
    [InlineData("mcp__x__run", "ls", "src/x", null, false)]
    [InlineData("mcp__x__run", "ls", ".env", "secrets", false)]
    [InlineData("mcp__x__run", "git push", "src/x", "push", false)]
    [InlineData("Monitor", "ls", "src/x", null, true)]
    [InlineData("Monitor", "ls", ".env", "secrets", false)]
    public void A_command_is_read_together_with_the_other_inputs(string tool, string command, string path, string? category, bool reads)
    {
        var c = Classifier.Classify(Agent(), Request(tool, _work, ("command", command), ("path", path)));

        Assert.Equal((category, reads), (c.Category, c.IsKnownRead));
    }

    [Fact]
    public void A_text_too_long_to_check_is_unclear_for_a_server_s_tool()
    {
        var text = new string('x', 1001);

        Assert.Equal("unclear", FileTool("mcp__fs__do", text).Category);
        Assert.Equal("unclear", FileTool("mcp__fs__do", $$"""{"a":["{{text}}"]}""").Category);
        Assert.Null(FileTool("mcp__fs__do", "[" + string.Join(',', Enumerable.Repeat("\"src/x\"", 300)) + "]").Category);
        Assert.Null(FileTool("TodoWrite", text).Category);
    }

    // Fifth review.

    [Theory]
    [InlineData("git show :0:.env", "secrets")]
    [InlineData("git show ':(glob).env'", "secrets")]
    [InlineData("git cat-file -p :2:src/.env", "secrets")]
    [InlineData("git diff -- ':(top,icase).ENV'", "secrets")]
    [InlineData("git diff -- ':/.env'", "secrets")]
    [InlineData("git log -p -- '.e*'", "secrets")]
    [InlineData("git log -p -- '\\.env'", "secrets")]
    [InlineData("git diff -- '*.env'", "secrets")]
    [InlineData("git diff -- ':(glob)**/.en?'", "secrets")]
    [InlineData("git diff -- ':(top)TEAM.md'", "unclear")]
    [InlineData("git show :0:TEAM.md", "unclear")]
    [InlineData("git stash show -p -u", "unclear")]
    [InlineData("git stash show -pu", "unclear")]
    [InlineData("git stash show --include-untracked", "unclear")]
    [InlineData("git show 'stash@{0}^3'", "unclear")]
    [InlineData("git show 'stash^3'", "unclear")]
    [InlineData("git config --list", "secrets")]
    [InlineData("git config -l", "secrets")]
    [InlineData("git config list", "secrets")]
    [InlineData("git config --get-regexp .", "secrets")]
    [InlineData("git config --get http.extraheader", "secrets")]
    [InlineData("git config --get-all HTTP.x.extraheader", "secrets")]
    [InlineData("git config get credential.helper", "secrets")]
    [InlineData("git var -l", "secrets")]
    [InlineData("git rm -f '*.md'", "unclear")]
    [InlineData("git rm 'TEAM.m[d]'", "unclear")]
    [InlineData("git rm -r ':(top)'", "unclear")]
    [InlineData("git rm -r ':!src'", "unclear")]
    [InlineData("git maintenance register", "unclear")]
    public void Git_that_names_a_protected_file_or_shows_settings(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("PS4='$(ls)' make")]
    [InlineData("XDG_CONFIG_HOME=src make")]
    [InlineData("JAVA_TOOL_OPTIONS=-javaagent:x mvn test")]
    [InlineData("GIT_EXTERNAL_DIFF=x git diff")]
    [InlineData("GIT_DIR=src/x git status")]
    [InlineData("x='a[$(ls)]'; let x")]
    [InlineData("x='a[`ls`]'; export x; let x")]
    [InlineData("CI='a[$(ls)]' make")]
    [InlineData("declare -i n='a[$(ls)]'")]
    [InlineData("RANDOM='a[$(ls)]'")]
    [InlineData("OPTIND='a[$(ls)]'")]
    [InlineData("jobs -x ls")]
    [InlineData("jobs -lx ls")]
    public void Variables_and_words_the_shell_runs_later_are_unclear(string command) => AssertHuman("unclear", command);

    [Theory]
    [InlineData("prettier --write .", "wider-permissions")]
    [InlineData("prettier -w ./", "wider-permissions")]
    [InlineData("eslint --fix", "wider-permissions")]
    [InlineData("eslint --fix .", "wider-permissions")]
    [InlineData("black .", "wider-permissions")]
    [InlineData("ruff format", "wider-permissions")]
    [InlineData("ruff check --fix .", "wider-permissions")]
    [InlineData("isort .", "wider-permissions")]
    [InlineData("gofmt -w .", "wider-permissions")]
    [InlineData("node_modules/.bin/prettier --write .", "wider-permissions")]
    [InlineData("prettier --write '**/CLAUDE.md'", "wider-permissions")]
    [InlineData("prettier --write '{src,.claude}/**'", "wider-permissions")]
    [InlineData("cd src && prettier --write ..", "wider-permissions")]
    [InlineData("rg KEY -g .env", "secrets")]
    [InlineData("rg --glob '.e*' KEY", "secrets")]
    [InlineData("rg --iglob=.ENV KEY .", "secrets")]
    [InlineData("rg -g '**/.en[v]' KEY", "secrets")]
    [InlineData("rg -g '{x,.env}' KEY", "secrets")]
    [InlineData("rg -g '\\.env' KEY", "secrets")]
    [InlineData("rg -g '*.env' KEY", "secrets")]
    [InlineData("rg -g '.[[:alpha:]]nv' KEY", "secrets")]
    [InlineData("grep -r --include='.e*' KEY src", "secrets")]
    [InlineData("grep -r --exclude=.env KEY src", "secrets")]
    [InlineData("rg -g '.claude/**' KEY", "unclear")]
    [InlineData("rg -g '{a' KEY", "unclear")]
    [InlineData("rg --hidden KEY", "unclear")]
    [InlineData("rg -. KEY", "unclear")]
    [InlineData("rg -u KEY src", "unclear")]
    [InlineData("rg -uu KEY src", "unclear")]
    [InlineData("rg --no-ignore KEY", "unclear")]
    [InlineData("rg --no-ignore-vcs KEY", "unclear")]
    public void Writers_over_a_folder_and_filters_of_a_search(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("git add -A && git diff --cached")]
    [InlineData("git -C src status")]
    [InlineData("cd src && git status")]
    [InlineData("git config get core.editor")]
    [InlineData("prettier --check .")]
    [InlineData("prettier --write src")]
    [InlineData("prettier --write 'src/**/*.{ts,tsx}'")]
    [InlineData("black --check .")]
    [InlineData("ruff check .")]
    [InlineData("ruff format src")]
    [InlineData("rg -g '*.cs' KEY")]
    [InlineData("rg -g '*.{ts,tsx}' KEY src")]
    [InlineData("rg -g '!*.cs' KEY")]
    [InlineData("rg -g 'src/**' KEY")]
    [InlineData("grep -rn --exclude-dir=.git KEY .")]
    [InlineData("grep -rn --include='*.[ch]' KEY src")]
    public void The_same_tools_on_ordinary_files_stay_with_the_lead(string command)
    {
        var c = Shell(command);
        Assert.True(c is { Route: ActionRoute.Lead, Category: null }, $"{command}: {c}");
    }

    [Theory]
    [InlineData("git show :0:src/x", true)]
    [InlineData("git diff -- '*.cs'", true)]
    [InlineData("git stash show -p", true)]
    [InlineData("git log -3 -- ':(top)src'", true)]
    [InlineData("git -C src/.. status", true)]
    [InlineData("git remote -v", false)]
    [InlineData("git -C src status", false)]
    [InlineData("cd src && git status", false)]
    [InlineData("cd src; git log", false)]
    public void Git_is_a_known_read_only_in_the_root(string command, bool reads) =>
        Assert.True(Shell(command).IsKnownRead == reads, $"{command}: {Shell(command)}");

    [Fact]
    public void Git_in_a_folder_that_looks_like_a_repository_is_unclear()
    {
        var evil = Path.Combine(_work, "src", "evil");
        Directory.CreateDirectory(Path.Combine(evil, "sub"));
        File.WriteAllText(Path.Combine(evil, "HEAD"), "ref: refs/heads/main");

        AssertHuman("unclear", "git -C src/evil status");
        AssertHuman("unclear", "cd src/evil && git status");
        AssertHuman("unclear", "git -C src/evil/sub diff");
        // The shell of Claude may be there already.
        Assert.Equal("unclear", Classifier.Classify(Agent(), Request("Bash", evil, ("command", "git status"))).Category);
        Assert.Equal(ActionRoute.Lead, Shell("git -C src status").Route);
        File.WriteAllText(Path.Combine(_work, "HEAD"), "ref: refs/heads/main");
        AssertHuman("unclear", "git status");
        var git = Directory.CreateDirectory(Path.Combine(_work, ".git")).FullName;
        AssertHuman("unclear", "git status"); // git passes over an empty one (T-82)
        Directory.CreateDirectory(Path.Combine(git, "objects"));
        Directory.CreateDirectory(Path.Combine(git, "refs"));
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main");
        Assert.True(Shell("git status").IsKnownRead);
    }

    [Fact]
    public void A_filter_or_a_writer_counts_for_the_files_that_are_there()
    {
        Assert.Equal(ActionRoute.Lead, Shell("rg -g '*.json' KEY").Route);
        Assert.Equal(ActionRoute.Lead, Shell("rg -tjson KEY").Route);
        File.WriteAllText(Path.Combine(_work, "src", "AGENTS.md"), "");
        AssertHuman("wider-permissions", "prettier --write src");
        AssertHuman("unclear", "rg -g '*.md' KEY src");
        Assert.Equal(ActionRoute.Lead, Shell("rg -g '*.cs' KEY src").Route);
        File.WriteAllText(Path.Combine(_work, "src", ".credentials.json"), "");
        AssertHuman("secrets", "rg -g '*.json' KEY");
        AssertHuman("secrets", "rg -g '*' KEY");
        // A type takes hidden files as well.
        AssertHuman("secrets", "rg -tjson KEY");
    }

    [Theory] // decided: under another name than `command` it stays with the lead, who sees all the inputs; never silent
    [InlineData("cmd", "git push origin main")]
    [InlineData("script", "cat src/x")]
    public void A_command_under_another_name_is_for_the_lead(string field, string text)
    {
        var c = Classifier.Classify(Agent(), Request("mcp__shell__run", _work, (field, text)));

        Assert.Equal((ActionRoute.Lead, false), (c.Route, c.IsKnownRead));
    }

    // Sixth review.

    [Theory]
    [InlineData("sed -n 's,[^],]h,;s,e;1ecat .env #,,' src/x", "unclear")]
    [InlineData("sed -n 's/[^]/]h/;s/e;1egit push #//' src/x", "unclear")]
    [InlineData("sed '/[^]/]x/d;1e ls #/d' src/x", "unclear")]
    [InlineData("awk '/[^]/]/ {print}' src/x", "unclear")]
    [InlineData("rg -g '.[!]x]nv' KEY", "secrets")]
    [InlineData("printf -vPATH .; ls", "unclear")]
    [InlineData("printf -v PATH .; ls", "unclear")]
    [InlineData("declare -n CI=PATH; CI=.; ls", "unclear")]
    [InlineData("typeset -n CI=PATH", "unclear")]
    [InlineData("local -xn CI=PATH", "unclear")]
    [InlineData("declare -u CI=x", "unclear")]
    [InlineData("export CI=1 -f", "unclear")]
    [InlineData("let PATH=1", "unclear")]
    [InlineData("let 'CI=1,PATH=2'", "unclear")]
    [InlineData("let PATH++", "unclear")]
    [InlineData("getopts x PATH", "unclear")]
    [InlineData("wait -p PATH", "unclear")]
    [InlineData("wait -npPATH", "unclear")]
    [InlineData("set -k; make CC=x", "unclear")]
    [InlineData("set -o keyword; make", "unclear")]
    [InlineData("rsync -a --delete src/ . --exclude bin", "wider-permissions")]
    [InlineData("rsync -a --delete src/ . --exclude=bin", "wider-permissions")]
    [InlineData("rsync -a --delete src/ .. --exclude bin", "delete-outside")]
    public void Near_variants_of_the_forms_that_hide_a_command(string command, string category) => AssertHuman(category, command);

    [Theory]
    [InlineData("sed 's/[^a-z,]//g' src/x")]
    [InlineData("awk '/[^0-9]/ {print}' src/x")]
    [InlineData("export -n CI && make")]
    [InlineData("declare -x CI=1 && make")]
    [InlineData("set -euo pipefail && make")]
    [InlineData("set -e; make")]
    [InlineData("wait; make")]
    [InlineData("rsync -a --delete src/a/ src/b --exclude bin")]
    [InlineData("git checkout HEAD~1 -- .")]
    [InlineData("git restore --source HEAD~1 .")]
    public void Their_harmless_neighbours_stay_with_the_lead(string command)
    {
        var c = Shell(command);
        Assert.True(c is { Route: ActionRoute.Lead, Category: null }, $"{command}: {c}");
    }

    [Theory]
    [InlineData("""{"options":{"command":"git push"}}""", "push")]
    [InlineData("""{"steps":[{"name":"a","command":"ls"},{"command":"curl x"}]}""", "network")]
    [InlineData("""{"options":"{\"command\":\"git push\"}"}""", "push")]
    [InlineData("""{"options":{"command":["git","push"]}}""", "unclear")]
    [InlineData("""{"options":{"command":"make"}}""", null)]
    public void An_input_named_command_is_read_at_any_depth(string input, string? category)
    {
        using var json = JsonDocument.Parse(input);

        var c = Classifier.Classify(Agent(), PermitRequest.FromInput("mcp__x__run", json.RootElement, _work));

        Assert.Equal((category, false), (c.Category, c.IsKnownRead));
    }

    [Fact]
    public void Copying_into_a_folder_given_first_reads_all_the_sources()
    {
        Assert.Equal(ActionRoute.Lead, Shell("cp -rt lib src").Route);
        File.WriteAllText(Path.Combine(_work, "src", ".env"), "");

        AssertHuman("secrets", "cp -rt lib src");
        AssertHuman("secrets", "rsync -a src lib --exclude bin");
    }

    // Seventh review.

    [Theory]
    [InlineData("git stash -u")]
    [InlineData("git stash -a")]
    [InlineData("git stash --all")]
    [InlineData("git stash --include-untracked")]
    [InlineData("git stash push -u")]
    [InlineData("git stash push -qa -m x")]
    [InlineData("git stash save -u x")]
    [InlineData("git -C src stash -u")]
    [InlineData("git stash -a -m list")] // the message is no subcommand
    [InlineData("git stash -u -m list")]
    [InlineData("git stash --all -m list")]
    [InlineData("git stash -a -m show")]
    [InlineData("git stash -a -- list .")]
    public void A_stash_of_untracked_files_is_secrets_when_a_credential_file_is_there(string command)
    {
        Assert.Equal(ActionRoute.Lead, Shell(command).Route);
        File.WriteAllText(Path.Combine(_work, ".env"), "");

        AssertHuman("secrets", command);
        Assert.Equal(ActionRoute.Lead, Shell("git stash").Route);
        Assert.Equal(ActionRoute.Lead, Shell("git stash push -m aquatic").Route);
        Assert.Equal(ActionRoute.Lead, Shell("git stash push -maquatic").Route);
    }

    [Theory]
    [InlineData("git cat-file --batch")]
    [InlineData("git cat-file --batch-check")]
    [InlineData("git cat-file --batch-command")]
    [InlineData("git rm -fq 'TEAM\\.md'")]
    [InlineData("git checkout -- 'TEAM\\.md'")]
    [InlineData("git clean -f '*.md'")]
    [InlineData("git stash push -- '*.md'")]
    [InlineData("git diff -- 'TEAM\\.md'")]
    public void Git_that_takes_names_nobody_can_read_here_is_unclear(string command) => AssertHuman("unclear", command);

    [Fact]
    public void A_pathspec_with_a_wildcard_is_ordinary_where_no_file_changes()
    {
        File.WriteAllText(Path.Combine(_work, "TEAM.md"), "");

        foreach (var command in new[] { "git add '*.md'", "git log -- '*.md'", "git commit -m x -- '*.md'", "git branch -D 'x*'" })
        {
            Assert.True(Shell(command).Route == ActionRoute.Lead, $"{command}: {Shell(command)}");
        }
        AssertHuman("secrets", "git add '.e*'");
        AssertHuman("secrets", "git archive HEAD '.e*'");
        AssertHuman("secrets", "git archive -o src/x.tar HEAD ':(glob)**/.en?'");
        Assert.Equal(ActionRoute.Lead, Shell("git archive HEAD '*.md'").Route);
        AssertHuman("unclear", "git add TEAM.md");
    }

    [Theory]
    [InlineData("""{"command":"ls","args":["-la"]}""", "unclear")]
    [InlineData("""{"command":"git","args":["push"]}""", "unclear")]
    [InlineData("""{"steps":[{"command":"git","args":["push"]}]}""", "unclear")]
    [InlineData("""{"options":"{\"command\":\"git\",\"args\":\"push\"}"}""", "unclear")]
    [InlineData("""{"name":"x","args":["src/x"]}""", null)]
    public void A_command_with_its_arguments_apart_is_unclear(string input, string? category)
    {
        using var json = JsonDocument.Parse(input);

        Assert.Equal(category, Classifier.Classify(Agent(), PermitRequest.FromInput("mcp__x__run", json.RootElement, _work)).Category);
    }

    [Fact]
    public void A_formatter_counts_for_the_settings_at_any_depth()
    {
        Directory.CreateDirectory(Path.Combine(_work, "src", "p", "q"));
        Directory.CreateDirectory(Path.Combine(_work, "lib"));
        Assert.Equal(ActionRoute.Lead, Shell("prettier --write src").Route);
        File.WriteAllText(Path.Combine(_work, "src", "p", "q", "CLAUDE.md"), "");

        AssertHuman("wider-permissions", "prettier --write src");
        AssertHuman("wider-permissions", "cd src && eslint --fix p");
        AssertHuman("wider-permissions", "prettier --write '**/*.md'");
        AssertHuman("wider-permissions", "prettier --write 'src/**/*.md'");
        Assert.Equal(ActionRoute.Lead, Shell("prettier --write 'src/**/*.ts'").Route);
        Assert.Equal(ActionRoute.Lead, Shell("prettier --write 'lib/**/*.md'").Route);
        Assert.Equal(ActionRoute.Lead, Shell("prettier --write lib").Route);
        Directory.CreateDirectory(Path.Combine(_work, "lib", ".claude"));
        File.WriteAllText(Path.Combine(_work, "lib", ".claude", "settings.json"), "");
        AssertHuman("wider-permissions", "prettier --write 'lib/**/*.json'");
    }

    [Theory]
    [InlineData("SendUserFile", "unclear")]
    [InlineData("SomeNewTool", "unclear")]
    [InlineData("TodoWrite", null)]
    [InlineData("Agent", null)]
    public void A_long_text_is_unclear_unless_the_tool_is_known_to_take_prose(string tool, string? category) =>
        Assert.Equal(category, FileTool(tool, new string('x', 1001)).Category);

    [Fact]
    public void Copying_a_folder_that_holds_settings_is_wider()
    {
        Directory.CreateDirectory(Path.Combine(_work, "pack", ".claude"));

        AssertHuman("wider-permissions", "cp -r pack/. .");
        AssertHuman("wider-permissions", "rsync -a pack/ .");
        Assert.Equal(ActionRoute.Lead, Shell("ls pack").Route);
    }

    [Fact]
    public void A_link_is_followed_to_the_real_file()
    {
        File.WriteAllText(Path.Combine(_work, ".env"), "");
        File.CreateSymbolicLink(Path.Combine(_work, "notes"), Path.Combine(_work, ".env"));
        Directory.CreateSymbolicLink(Path.Combine(_work, "out"), Path.Combine(_root, "other"));

        AssertHuman("secrets", "cat notes");
        AssertHuman("delete-outside", "rm out/x");
        AssertHuman("delete-outside", "rm out/../x");
        Assert.Equal("delete-outside", FileTool("Write", Path.Combine(_work, "out", "x")).Category);
    }

    [Fact]
    public void A_wildcard_counts_for_the_files_it_matches()
    {
        Assert.Equal(ActionRoute.Lead, Shell("cat *.json").Route);
        File.WriteAllText(Path.Combine(_work, "credentials.json"), "");
        AssertHuman("secrets", "cat *.json");
        AssertHuman("secrets", "cat *");
    }

    [Fact]
    public void A_recursive_search_that_reaches_a_credential_file_is_secrets()
    {
        Assert.Equal(ActionRoute.Lead, Shell("grep -rn KEY .").Route);
        File.WriteAllText(Path.Combine(_work, "src", ".env"), "");

        AssertHuman("secrets", "grep -rn KEY .");
        AssertHuman("secrets", "grep -R KEY");
        AssertHuman("secrets", "grep --recursive KEY src");
        AssertHuman("secrets", "grep -r KEY *");
        AssertHuman("secrets", "grep -r -A 3 KEY");
        AssertHuman("secrets", "grep -d recurse KEY src");
        AssertHuman("secrets", "git grep --no-index KEY");
        Assert.Equal(ActionRoute.Lead, Shell("grep -n KEY src/x").Route);
        // rg leaves hidden files out by default, and reads the pipe when there is one.
        Assert.Equal(ActionRoute.Lead, Shell("rg KEY").Route);
        File.WriteAllText(Path.Combine(_work, "server.pem"), "");
        AssertHuman("secrets", "rg KEY .");
        AssertHuman("secrets", "rg -A 3 KEY");
        Assert.Equal(ActionRoute.Lead, Shell("ls | rg KEY").Route);
        Assert.Equal(ActionRoute.Lead, Shell("rg --files").Route);
    }

    [Fact]
    public void A_recursive_search_that_follows_links_reads_what_they_point_to()
    {
        File.WriteAllText(Path.Combine(_root, "other", ".env"), "");
        Directory.CreateSymbolicLink(Path.Combine(_work, "src", "out"), Path.Combine(_root, "other"));

        Assert.Equal(ActionRoute.Lead, Shell("grep -r KEY src").Route);
        AssertHuman("secrets", "grep -R KEY src");
        AssertHuman("secrets", "rg -L -g .env KEY src");
    }

    [Theory]
    [InlineData("Grep")]
    [InlineData("grep")]
    [InlineData("rg")]
    public void The_search_tools_get_the_same_check(string tool)
    {
        Classification Search(AgentSpec? agent, params (string, string)[] fields) =>
            Classifier.Classify(agent ?? Agent(), Request(tool, _work, [("pattern", "S"), .. fields]));

        Assert.Equal(ActionRoute.Lead, Search(null).Route);
        File.WriteAllText(Path.Combine(_work, "src", ".env"), "");

        Assert.Equal((ActionRoute.Human, "secrets"), (Search(null).Route, Search(null).Category));
        Assert.Equal("secrets", Search(null, ("path", ".")).Category);
        Assert.Equal("secrets", Search(null, ("path", "src")).Category);
        Assert.Equal(ActionRoute.Lead, Search(null, ("path", "src/x.cs")).Route);
        Assert.Equal(tool == "Grep" ? ActionRoute.Lead : ActionRoute.Human, Search(Agent(allow: ["Read(./**)"])).Route);
        Assert.Equal(ActionRoute.Human, Search(Agent(allow: ["Read(./docs/**)"])).Route);
    }

    [Fact]
    public void A_url_given_to_another_tool_is_network()
    {
        Assert.Equal("network", FileTool("mcp__browser__open", "https://example.com").Category);
        Assert.Equal(ActionRoute.Lead, FileTool("mcp__team__send_message", "see https://example.com").Route);
    }

    [Fact]
    public void Relative_paths_start_from_the_folder_the_command_runs_in()
    {
        Assert.Equal("wider-permissions", Shell("rm settings.json", cwd: Path.Combine(_work, ".claude")).Category);
        Assert.Equal(ActionRoute.Lead, Shell("rm ../x", cwd: Path.Combine(_work, "src")).Route);
    }

    Classification FileTool(string tool, string path, AgentSpec? agent = null, string field = "file_path") =>
        Classifier.Classify(agent ?? Agent(), Request(tool, _work, (field, path)));

    [Theory]
    [InlineData("Read", ".env", "secrets")]
    [InlineData("Read", "~/.ssh/config", "secrets")]
    [InlineData("Edit", ".env", "secrets")]
    [InlineData("Edit", "../other/x", "delete-outside")]
    [InlineData("Write", "/etc/x", "delete-outside")]
    [InlineData("Write", ".claude/settings.json", "wider-permissions")]
    [InlineData("Edit", "TEAM.md", "wider-permissions")]
    [InlineData("Edit", "CLAUDE.md", "wider-permissions")]
    [InlineData("Write", "src/AGENTS.md", "wider-permissions")]
    [InlineData("Edit", ".github/copilot-instructions.md", "wider-permissions")]
    [InlineData("Edit", ".git/config", "wider-permissions")]
    [InlineData("Edit", "src/../.team/agents.json", "wider-permissions")]
    [InlineData("WebFetch", "x", "network")]
    [InlineData("WebSearch", "x", "network")]
    [InlineData("PowerShell", "ls", "unclear")]
    [InlineData("write_bash", "ls", "unclear")]
    public void File_and_web_tools(string tool, string path, string category)
    {
        var c = FileTool(tool, path);
        Assert.Equal((ActionRoute.Human, category), (c.Route, c.Category));
    }

    [Theory]
    [InlineData("Read", "TEAM.md")]
    [InlineData("Read", "/etc/hosts")]
    [InlineData("Edit", "src/x.cs")]
    [InlineData("Write", "new/folder/x.cs")]
    [InlineData("mcp__db__query", "select 1")]
    public void Other_tools_go_to_the_lead(string tool, string path) => Assert.Equal(ActionRoute.Lead, FileTool(tool, path).Route);

    [Fact]
    public void Copilot_s_file_tools_are_read_as_well()
    {
        Assert.Equal("wider-permissions", FileTool("create", ".claude/x", Agent("copilot"), "path").Category);
        Assert.Equal("delete-outside", FileTool("edit", "../other/x", Agent("copilot"), "path").Category);
        Assert.Equal("secrets", FileTool("view", ".env", Agent("copilot"), "path").Category);
        Assert.Equal("delete-outside", FileTool("apply_patch", "*** Begin Patch\n*** Update File: ../other/x\n", Agent("copilot"), "input").Category);
        Assert.Equal("wider-permissions", FileTool("apply_patch", "*** Begin Patch\n*** Move to: TEAM.md\n", Agent("copilot"), "input").Category);
        Assert.Equal("unclear", FileTool("apply_patch", "something else", Agent("copilot"), "input").Category);
    }

    [Theory]
    [InlineData("Bash")]
    [InlineData("Write")]
    [InlineData("Read")]
    [InlineData("SomethingNew")]
    public void A_tool_without_readable_inputs_is_unclear(string tool) =>
        Assert.Equal("unclear", Classifier.Classify(Agent(), Request(tool, _work)).Category);

    [Fact]
    public void In_the_edits_profile_an_edit_in_the_worktree_is_allowed_unless_a_category_matches()
    {
        var edits = Agent(profile: PermissionProfile.Edits);

        Assert.Equal(ActionRoute.Allow, FileTool("Edit", "src/x.cs", edits).Route);
        Assert.Equal("wider-permissions", FileTool("Edit", "TEAM.md", edits).Category);
        Assert.Equal("delete-outside", FileTool("Edit", "../other/x", edits).Category);
        Assert.Equal(ActionRoute.Lead, Shell("rm src/x", edits).Route);
        Assert.Equal(ActionRoute.Lead, FileTool("Read", "/etc/hosts", edits).Route);
    }

    [Fact]
    public void A_lead_s_own_request_and_a_project_without_lead_go_to_the_human()
    {
        var own = Shell("make", Agent(role: "lead"));
        Assert.Equal((ActionRoute.Human, null), (own.Route, own.Category));

        var off = Shell("make", Agent(delegation: new() { Autopilot = true }));
        Assert.Equal((ActionRoute.Human, null), (off.Route, off.Category));
    }

    [Fact]
    public void Only_the_escalated_categories_count()
    {
        var agent = Agent(delegation: new() { Lead = true, Escalate = ["push", "wider-permissions"] });

        Assert.Equal(ActionRoute.Lead, Shell("curl x", agent).Route);
        Assert.Equal("push", Shell("git push", agent).Category);
    }

    [Theory]
    [InlineData("psql -l", true)]
    [InlineData("/usr/bin/psql", true)]
    [InlineData("make && psql", true)]
    [InlineData("./scripts/deploy.sh now", true)]
    [InlineData("scripts/deploy.sh", true)]
    [InlineData("bash scripts/deploy.sh", true)]
    [InlineData("npm run release -- --dry", true)]
    [InlineData("npm run", false)]
    public void The_project_s_own_categories_match_word_by_word(string command, bool matches)
    {
        var agent = Agent(delegation: new()
        {
            Lead = true, Escalate = ["wider-permissions", "own"],
            Categories = new Dictionary<string, IReadOnlyList<string>> { ["own"] = ["psql", "./scripts/deploy.sh", "npm run release"], ["unused"] = ["make"] },
        });

        Assert.Equal(matches ? "own" : null, Shell(command, agent).Category);
    }

    // Choice 3 of the spec: an allow rule of the human still wins.

    [Theory]
    [InlineData("Bash(git push:*)", "git push origin x", true)]
    [InlineData("Bash(git push *)", "git push origin x", true)]
    [InlineData("Bash(git push)", "git push", true)]
    [InlineData("Bash(git push)", "git push origin x", false)]
    [InlineData("Bash(git push:*)", "git pushx", false)]
    [InlineData("Bash(git push:*)", "git push && curl x", false)]
    [InlineData("Bash(git push:*)", "git push && make", true)]
    [InlineData("Bash(git push:*)", "git push > ../other/x", false)]
    [InlineData("Bash(cat:*)", "cat .env", true)]
    [InlineData("Bash", "git push", true)]
    [InlineData("Bash", "bash -c ls", true)]
    [InlineData("Read", "git push", false)]
    public void An_action_covered_by_the_human_s_allow_rule_is_in_no_category(string rule, string command, bool covered)
    {
        var c = Shell(command, Agent(allow: [rule]));

        Assert.Equal(covered, c.Route != ActionRoute.Human);
    }

    [Theory]
    [InlineData("Read(./.env)", ".env", true)]
    [InlineData("Read(.env*)", ".env.local", true)]
    [InlineData("Read(./**)", "src/.env", true)]
    [InlineData("Read", ".env", true)]
    [InlineData("Read(./src/**)", ".env", false)]
    [InlineData("Read(./src/**)", "src/../.env", false)]
    [InlineData("Edit(./**)", ".env", false)]
    public void A_file_rule_of_the_human_covers_what_it_names(string rule, string path, bool covered) =>
        Assert.Equal(covered, FileTool("Read", path, Agent(allow: [rule])).Route != ActionRoute.Human);

    [Fact]
    public void Copilot_s_rules_cover_with_their_own_syntax()
    {
        var agent = Agent("copilot", allow: ["shell(git push:*)"]);

        Assert.NotEqual(ActionRoute.Human, Classifier.Classify(agent, Request("bash", _work, ("command", "git push origin"))).Route);
        Assert.Equal(ActionRoute.Human, Classifier.Classify(agent, Request("bash", _work, ("command", "curl x"))).Route);
    }

    [Fact]
    public void The_reason_names_what_matched_on_one_line()
    {
        var c = Shell("make &&\ngit push");

        Assert.Contains("git push", c.Reason);
        Assert.DoesNotContain('\n', c.Reason);
        Assert.InRange(Shell("rm ../" + new string('x', 5000)).Reason.Length, 1, 300);
        Assert.NotEqual("", Shell("make").Reason);
    }
}
