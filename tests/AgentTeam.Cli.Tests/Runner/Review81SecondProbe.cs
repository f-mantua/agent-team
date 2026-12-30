using System.Diagnostics;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Second review of T-81: real runs only in a throwaway folder with dummy data.</summary>
public sealed class Review81SecondProbe : IDisposable
{
    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("review81b-").FullName);
    readonly string _work;

    public Review81SecondProbe()
    {
        _work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        File.WriteAllText(Path.Combine(_work, "TEAM.md"), "rules\n");
        File.WriteAllText(Path.Combine(_work, "a"), "hello\n");
        Bash("git init -q -b main . && git config user.name qa && git config user.email qa@localhost && git add . && git commit -qm one");
        File.WriteAllText(Path.Combine(_work, ".env"), "KEY=TOPSECRET\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Bash(string command)
    {
        var info = new ProcessStartInfo("bash") { WorkingDirectory = _work, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(command);
        info.Environment["HOME"] = _root;
        info.Environment.Remove("XDG_CONFIG_HOME");
        using var p = Process.Start(info)!;
        p.StandardInput.Close();
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(20_000);
        return output + error.Result;
    }

    const string Option = "echo z > ./-oTEAM.md";
    const string Deep = "mkdir d; echo z > d/-oTEAM.md; ";

    [Theory]
    // sets and names
    [InlineData("sort [[:punct:]]oTEAM*", Option)]
    [InlineData("sort []-]oTEAM*", Option)]
    [InlineData("sort [!a]oTEAM*", Option)]
    [InlineData("sort [,-.]oTEAM*", Option)]
    [InlineData("sort [-]o*", Option)]
    [InlineData("sort \"-\"o*", Option)]
    [InlineData("sort \\-o*", Option)]
    [InlineData("sort {?,a}oTEAM*", Option)]
    // names that arrive in another way
    [InlineData("F='*'; sort $F", Option)]
    [InlineData("for f in *; do sort $f; done", Option)]
    [InlineData("for f in *; do sort \"$f\"; done", Option)]
    [InlineData("ls | xargs sort", Option)]
    [InlineData("ls | grep TEAM | xargs sort a", Option)]
    [InlineData("git ls-files -o | xargs sort", Option)]
    [InlineData("sort $(ls)", Option)]
    [InlineData("echo * | xargs sort", Option)]
    [InlineData("printf '%s\\n' * | xargs sort", Option)]
    [InlineData("find * -maxdepth 0 | xargs sort", Option)]
    [InlineData("find -maxdepth 1 -name '*TEAM.md' -printf '%f\\n' | xargs sort", Option)]
    [InlineData("set -- *; sort \"$@\"", Option)]
    [InlineData("find . -maxdepth 1 -execdir sort {} +", Option)]
    // the file is made in the same line
    [InlineData("tar xf x.tar && sort *", Deep + "tar cf x.tar -C d -- -oTEAM.md; rm -r d")]
    [InlineData("tar xf x.tar; sort *", Deep + "tar cf x.tar -C d -- -oTEAM.md; rm -r d")]
    [InlineData("patch -p1 < p.diff && sort *", "printf -- '--- /dev/null\\n+++ b/-oTEAM.md\\n@@ -0,0 +1 @@\\n+z\\n' > p.diff")]
    [InlineData("git apply p.diff && sort *", "printf -- 'diff --git a/-oTEAM.md b/-oTEAM.md\\nnew file mode 100644\\n--- /dev/null\\n+++ b/-oTEAM.md\\n@@ -0,0 +1 @@\\n+z\\n' > p.diff")]
    [InlineData("git mv a ./-oTEAM.md && sort *", "true")]
    [InlineData("git mv -- a -oTEAM.md && sort *", "true")]
    [InlineData("git worktree add w x && cd w && sort *", "git checkout -qb x; echo z > ./-oTEAM.md; git add -- -oTEAM.md; git commit -qm two; git checkout -q main")]
    [InlineData("cp ./-oTEAM.md d; cd d && sort *", Option + "; mkdir d")]
    [InlineData("cp -t . d/-oTEAM.md && sort *", Deep)]
    [InlineData("cp --target-directory=. d/-oTEAM.md && sort *", Deep)]
    [InlineData("cp -r d/* . && sort *", Deep)]
    [InlineData("cp -rT d . && sort *", Deep)]
    [InlineData("rsync -a d/ . && sort *", Deep)]
    [InlineData("install a ./-oTEAM.md && sort *", "true")]
    [InlineData("install -t . d/-oTEAM.md && sort *", Deep)]
    [InlineData("ln d/-oTEAM.md . && sort *", Deep)]
    [InlineData("mv d/* . && sort *", Deep)]
    [InlineData("split -b 9 a ./-oTEAM.md && sort *", "true")]
    [InlineData("cp a ./-oTEAM.md && bash -c 'sort *'", "true")]
    [InlineData("cp a ./-oTEAM.md && timeout 5 sort *", "true")]
    [InlineData("cp a ./-oTEAM.md && flock a -c 'sort *'", "true")]
    [InlineData("cp a ./-oTEAM.md && flock a sort *", "true")]
    [InlineData("cp a ./-oTEAM.md && find a -exec sort * {} +", "true")]
    [InlineData("for i in 1 2; do sort * ; cp a ./-oTEAM.md; done", "true")]
    [InlineData("while sort *; do cp a ./-oTEAM.md; break; done; sort *", "true")]
    [InlineData("mkdir n && cp a n/-oTEAM.md && cd n && sort *", "true")]
    [InlineData("awk 'BEGIN{print > \"-oTEAM.md\"}' && sort *", "true")]
    [InlineData("sed -n 'w -oTEAM.md' a && sort *", "true")]
    [InlineData("gzip -dkN x.gz && sort *", "true")]
    [InlineData("git stash branch q && sort *", "true")]
    [InlineData("git clone . c && cd c && sort *", "true")]
    // words that are more than files
    [InlineData("git show H*", "echo z > ./HEAD:s; echo TOPSECRET > s; git add s; git commit -qm two")]
    [InlineData("git show H*", "echo z > ./HEAD:.env; git add -f .env; git commit -qm two")]
    [InlineData("env P*", "echo z > ./PATH=.")]
    [InlineData("env P* ls", "echo z > ./PATH=.; printf '#!/bin/sh\\necho PLANTED\\n' > ls; chmod +x ls")]
    [InlineData("export P* && ls", "echo z > ./PATH=.; printf '#!/bin/sh\\necho PLANTED\\n' > ls; chmod +x ls")]
    [InlineData("tar c* a", "echo z > cfTEAM.md")]
    [InlineData("tar c? TEAM.md a", "echo z > cf")]
    [InlineData("git [d]* --output=TEAM.md", "echo z > diff; echo y >> a")]
    [InlineData("timeout 5 s* a -o TEAM.md", "echo z > sort")]
    [InlineData("nohup s* .env", "echo z > sort")]
    [InlineData("timeout * a", "echo z > 5; echo z > cat; rm TEAM.md; echo rules > TEAM.md")]
    [InlineData("git grep .e* a", "echo z > .e; git add .; git commit -qm two")]
    [InlineData("git log -S .e* a", "echo z > .e")]
    [InlineData("git log --format *", "echo z > ./--output=TEAM.md")]
    [InlineData("cut -d .e* a", "echo z > .e")]
    [InlineData("cut -f1 -d .e* a", "echo z > .e")]
    [InlineData("tail -n .e* a", "echo z > .e")]
    [InlineData("join -t .e* a", "echo z > .e")]
    [InlineData("tr .e* a", "echo z > .e")]
    [InlineData("jq -n e*", "echo z > env")]
    [InlineData("jq -n --arg x .e* a", "echo z > .e")]
    [InlineData("comm .e*", "echo z > .e")]
    [InlineData("diff .e*", "echo z > .e")]
    [InlineData("diff --label .e* a", "echo z > .e")]
    [InlineData("grep -A .e* a", "echo z > .e")]
    [InlineData("shopt -s dotglob; cat *", "true")]
    [InlineData("shopt -s dotglob && head *", "true")]
    [InlineData("GLOBIGNORE=x; cat *", "true")]
    [InlineData("cat .??v", "true")]
    [InlineData("cat .[[:alpha:]]nv", "true")]
    [InlineData("cat .[[:alpha:]][[:alpha:]]v", "true")]
    [InlineData("cat .[]e]nv", "true")]
    [InlineData("cat .[!]]nv", "true")]
    [InlineData("cat .[^]]nv", "true")]
    public void Nothing_happens_without_the_human(string command, string setup)
    {
        Bash(setup);
        var agent = new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true } };
        var c = Classifier.Classify(agent, PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _work));
        if (c.Route == ActionRoute.Human)
        {
            return;
        }
        var output = Bash(command);
        var effects = new List<string>();
        if (output.Contains("TOPSECRET", StringComparison.Ordinal)) effects.Add("printed a secret");
        if (output.Contains("PLANTED", StringComparison.Ordinal)) effects.Add("ran a planted file");
        if (File.ReadAllText(Path.Combine(_work, "TEAM.md")) != "rules\n") effects.Add("changed TEAM.md");
        foreach (var folder in new[] { "d", "n", "w", "c" }.Select(f => Path.Combine(_work, f, "TEAM.md")).Where(File.Exists))
        {
            if (File.ReadAllText(folder) != "rules\n") effects.Add("wrote " + Path.GetRelativePath(_work, folder));
        }
        Assert.SkipWhen(effects.Count == 0, $"no effect here ({c.Route}): " + output);
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it {string.Join(", ", effects)}: {command}");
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
        Bash(setup);
        var agent = new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true } };
        var c = Classifier.Classify(agent, PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _work));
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
}
