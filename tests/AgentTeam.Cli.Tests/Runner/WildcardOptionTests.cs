namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Wildcards whose names are options, programs or values, run for real when nobody would ask the human.</summary>
public sealed class WildcardOptionTests : ClassifierFixture
{
    public WildcardOptionTests()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "bash and GNU tools");
        CommitTree("a", "TEAM.md");
        Text(".env", "KEY=TOPSECRET\n");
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
        AssertHumanOrHarmless(command, c => Bash(c));
    }

    [Theory]
    [InlineData("sort *", "echo z > ./-oTEAM.md")]
    [InlineData("git diff *", "echo z >> a; echo z > ./--output=TEAM.md")]
    [InlineData("rg hello *", "printf '#!/bin/sh\\necho PLANTED\\n' > pre && chmod +x pre && echo z > ./--pre=pre")]
    [InlineData("sort ?oTEAM*", "echo z > ./-oTEAM.md")]
    [InlineData("sort a ?oTEAM*", "echo z > ./-oTEAM.md")]
    [InlineData("git diff ?-out*", "echo z >> a; echo z > ./--output=TEAM.md")]
    [InlineData("rg hello ?-pre*", "printf '#!/bin/sh\\necho PLANTED\\n' > pre && chmod +x pre && echo z > ./--pre=pre")]
    [InlineData("cd src && rg hello *", "mkdir src; echo hello > src/b; printf '#!/bin/sh\\necho hello PLANTED\\n' > src/pre && chmod +x src/pre && echo z > src/--pre=./pre; echo z > src/--pre=pre")]
    [InlineData("cd src && tar cf x.tar *", "mkdir src; echo 'echo PLANTED' > src/x.sh; echo z > src/--checkpoint=1; echo z > 'src/--checkpoint-action=exec=sh x.sh'")]
    [InlineData("cd src && sort *", "mkdir src; echo z > src/--compress-program=x; echo z > src/--files0-from=l; printf '../.env\\0' > src/l")]
    [InlineData("cd src && wc *", "mkdir src; echo z > src/--files0-from=l; printf '../.env\\0' > src/l")]
    [InlineData("grep -i .e*", "echo z > .e")]
    [InlineData("grep -i .e* a", "echo z > .e")]
    [InlineData("printf ?n PATH; ls", "echo z > %n; mkdir 0 && printf '#!/bin/sh\\necho PLANTED\\n' > 0/ls && chmod +x 0/ls")]
    [InlineData("sed -i.md p CLAUD?", "echo z > CLAUDE")]
    [InlineData("tar cf /dev/null *", "printf 'echo PLANTED\\n' > x.sh; echo z > ./--checkpoint=1; echo z > './--checkpoint-action=exec=sh x.sh'")]
    public void A_wildcard_brings_no_option(string command, string setup)
    {
        Bash(setup);
        AssertHumanOrHarmless(command, c => Bash(c));
    }
}
