using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Links that a line follows, makes or moves, names that are not what they look like, and what `git add` takes. Only classified.</summary>
public sealed class ShellLinksTests : ClassifierFixture
{
    public ShellLinksTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "links");
        Directory.CreateDirectory(Path.Combine(Work, "src", "deep"));
        Text("src/a");
    }

    [Fact] // case 4
    public void Cd_goes_back_by_the_name_of_a_link_and_by_its_target()
    {
        Link("l", "src/deep");

        AssertHuman("unclear", "cd l && cd ../.. && cat other/x");
        AssertHuman("unclear", "cd l; cd ..; cat ../other/x");
        AssertHuman("delete-outside", "cd l/../.. && rm other/x");
        AssertHuman("delete-outside", "cd l && cd . && cd ../.. && rm other/x");
        AssertLead("cd l && ls");
        AssertLead("cd l && cd .. && ls src");
        AssertLead("cd src/deep && cd ../.. && ls src");
    }

    [Fact] // case 6
    public void After_two_dashes_a_word_with_a_dash_is_a_name()
    {
        Text(".env");
        Link("-l", ".env");
        Link("-o", "../other/new");

        AssertHuman("secrets", "head -n 1 -- -l");
        AssertHuman("secrets", "wc -- src/a -l");
        AssertHuman("secrets", "cp -- -l src/b");
        AssertHuman("delete-outside", "cp src/a -- -o");
        AssertHuman("delete-outside", "tee -- -o");
        AssertLead("cat -- src/a");
    }

    [Fact] // case 7
    public void Copies_and_searches_that_follow_links_read_what_is_behind_them()
    {
        Link("src/d/x", "../../../other/x");

        AssertHuman("unclear", "cp -rL src/d out");
        AssertHuman("unclear", "cp -r --dereference src/d out");
        AssertHuman("unclear", "tar chf x.tar src/d");
        AssertHuman("unclear", "grep -R KEY src");
        AssertLead("cp -r src/d out");
        AssertLead("tar cf x.tar src/d");
        AssertLead("grep -r KEY src");
        File.WriteAllText(Path.Combine(Root, "other", ".env"), "");
        Link("src/d/o", "../../../other");
        AssertHuman("secrets", "grep -R KEY src");
    }

    [Fact] // case 8
    public void A_link_that_gets_another_place_makes_the_rest_of_the_line_unclear()
    {
        Link("src/d/l", "../a");

        AssertHuman("unclear", "mv src/d/l l && cat l");
        AssertHuman("unclear", "mv src/d d && cat d/l");
        AssertHuman("unclear", "mv src/d/* . && cat l");
        AssertHuman("unclear", "mv -t . src/d/l && cat l");
        AssertHuman("unclear", "cp -r src/d d && cat d/l");
        AssertHuman("unclear", "cp -P src/d/l l; echo z > l");
        AssertHuman("unclear", "rsync -a src/d/ d && cat d/l");
        AssertHuman("unclear", "git mv src/d/l l && cat l");
        AssertLead("mv src/d/l l");
        AssertLead("cat src/a && mv src/d/l l");
        AssertLead("mv src/a src/b && cat src/b");
        AssertLead("mv src/a* src/deep && ls src/deep");
        AssertLead("cp -r src/deep out && ls out");
        AssertLead("cp src/d/l b && cat b"); // the file, not the link
    }

    [Fact] // case 9
    public void The_copy_that_sed_keeps_is_checked()
    {
        AssertHuman("wider-permissions", "sed -i.md p TEAM");
        AssertHuman("wider-permissions", "sed --in-place=.json p .mcp");
        AssertHuman("wider-permissions", "sed -n -i.md p src/a CLAUDE");
        AssertLead("sed -i.bak p src/a");
        AssertLead("sed -i p src/a");
    }

    [Fact] // case 10
    public void Git_add_of_a_folder_with_credentials_is_secrets()
    {
        Text(".git/HEAD", "ref: refs/heads/main");
        Text(".env");
        foreach (var command in new[] { "git add .", "git add -A", "git add --all", "git add -- .", "git add ./", "git add :/", "git add ':!src'", "git -C src add -A", "cd src && git add -A", "git add -fA" })
        {
            AssertHuman("secrets", command);
        }
        foreach (var command in new[] { "git add '*'", "git add '.e*'", "git add --al", "git add --pathspec-from-file=src/a" })
        {
            Assert.True(Classify(command).Route == ActionRoute.Human, command);
        }
        AssertLead("git add '*.cs'");
        AssertLead("git add src");
        AssertLead("git add src/a");
        AssertLead("git add -u");
        AssertLead("cd src && git add .");

        Text(".gitignore", ".env\nout/\n");
        AssertLead("git add .");
        AssertLead("git add -A && git commit -m x");
        AssertHuman("secrets", "git add -f .");
        AssertHuman("secrets", "git add -Af");
        AssertHuman("secrets", "git add --forc .");
        AssertHuman("secrets", "git add --force :/");
        AssertHuman("secrets", "git add -f '*'");
        AssertHuman("secrets", "echo > .gitignore; git add .");
        AssertHuman("secrets", "sed -i /env/d .gitignore && git add -A");
    }

    [Fact] // T-82: git passes over a `.git` that is no repository
    public void An_empty_git_folder_does_not_hide_the_repository_above_or_a_planted_one()
    {
        Text(".gitignore", "/src/.env\n");
        Text("src/.env");
        Directory.CreateDirectory(Path.Combine(Work, "src", ".git"));
        AssertLead("cd src && git add -A");

        Text("src/HEAD", "ref: refs/heads/main");
        AssertHuman("unclear", "cd src && git status");
    }

    [Fact]
    public void With_force_any_ignored_file_counts()
    {
        Text(".git/HEAD", "ref: refs/heads/main");
        Text(".gitignore", "out/\n*.log\n");
        AssertLead("git add -f .");

        Text("src/x.log");
        Text("out/app");
        AssertHuman("secrets", "git add -f .");
        AssertHuman("secrets", "git add -f src");
        AssertHuman("secrets", "git add -f src/x.log");
        AssertHuman("secrets", "git add -f out/app");
        AssertHuman("secrets", "git add -f *");
        AssertLead("git add -f src/a");
        AssertLead("git add .");

        File.Delete(Path.Combine(Work, "src", "x.log"));
        Directory.Delete(Path.Combine(Work, "out"), recursive: true);
        Text(".gitignore", "[[:alpha:]].x\n"); // not read here: it may leave out anything
        AssertHuman("secrets", "git add -f src");
        AssertLead("git add src");
    }

    [Fact]
    public void A_shortened_or_unknown_option_of_cp_may_keep_links()
    {
        Link("src/d/l", "../a");
        foreach (var option in new[] { "--archive", "--arch", "--recurs", "--no-deref", "--link", "--copy-c", "--what-is-this" })
        {
            AssertHuman("unclear", $"cp {option} src/d/l l && cat l", "Bash(cp:*)");
        }
        AssertHuman("unclear", "cp --what-is-this src/a b && cat b", "Bash(cp:*)");
        AssertLead("cp --verb --pres=mode src/d/l l && cat l", "Bash(cp:*)");
        AssertLead("cp --arch src/a b && cat b", "Bash(cp:*)");
    }

    [Theory] // forms that git reads in its own way: they leave nothing out
    [InlineData("s**c\n.en**")]
    [InlineData("//.env")]
    [InlineData("***/.env\n.e***")]
    [InlineData(".env\\")]
    [InlineData(".env\n!b**/**")]
    public void An_odd_line_of_git_ignore_leaves_nothing_out(string rules)
    {
        Text(".git/HEAD", "ref: refs/heads/main");
        Text(".env");
        Text(".gitignore", rules);
        AssertHuman("secrets", "git add .");
        File.Delete(Path.Combine(Work, ".env"));
        Text("src/x");
        if (!rules.Contains('!'))
        {
            AssertHuman("secrets", "git add -f src"); // it may leave out anything
        }
    }

    [Fact]
    public void Git_add_counts_only_what_git_would_take()
    {
        Git("init", "-q");
        Git("config", "user.name", "x");
        Git("config", "user.email", "x@localhost");
        Directory.CreateDirectory(Path.Combine(Work, ".aws", "sso"));
        AssertLead("git add -A");
        Text(".aws/sso/token");
        AssertHuman("secrets", "git add -A");
        Directory.Delete(Path.Combine(Work, ".aws"), recursive: true);

        Text(".env.example", "KEY=");
        AssertHuman("secrets", "git add -A");
        Git("add", ".env.example");
        Git("commit", "-qm", "one");
        AssertLead("git add -A");
        AssertLead("git add -f .");
        Text(".env.example", "KEY=1");
        AssertHuman("secrets", "git add -A");
        Text(".gitignore", ".env*\n"); // of no use for a file that git has
        AssertHuman("secrets", "git add -A");
        AssertHuman("secrets", "git add .");
        AssertLead("git add src");
        Text(".env.example", "KEY=");
        AssertLead("git add -A");

        Git("update-index", "--index-version", "4"); // not read: git may have any (T-83)
        AssertHuman("secrets", "git add -A");
        Text(".gitignore", "");
        AssertHuman("secrets", "git add -A");
    }

    [Fact] // git skips no blank before `ref:`
    public void A_head_that_starts_with_a_blank_is_no_repository()
    {
        Text("HEAD", "ref: refs/heads/main");
        Text(".git/HEAD", " ref: refs/heads/main");
        Text(".git/objects/x");
        Text(".git/refs/x");
        AssertHuman("unclear", "git status");
        Text(".git/HEAD", "ref: refs/heads/main\n");
        Assert.True(Classify("git status").IsKnownRead);
    }

    [Fact] // case 11
    public void A_rule_covers_a_command_and_not_what_it_changes_for_the_others()
    {
        AssertHuman("unclear", "ln -s ../other o && cat o/x", "Bash(ln:*)");
        AssertHuman("unclear", "nohup ln -s ../other o && cat o/x", "Bash(ln:*)");
        AssertHuman("unclear", "ln -s ../other/n o && echo z > o", "Bash(ln:*)", "Bash(echo:*)");
        AssertHuman("unclear", "export PATH=./src; ls", "Bash(export:*)");
        AssertHuman("unclear", "printf '%n' PATH; ls", "Bash(printf:*)");
        AssertHuman("unclear", "read PATH < src/a; ls", "Bash(read:*)");
        AssertLead("ln -s ../other o", "Bash(ln:*)");
        AssertLead("ln -s ../other o && cat o/x", "Bash(ln:*)", "Bash(cat:*)");
        AssertLead("export CI=1; ls", "Bash(export:*)");
        AssertLead("printf '%s' x; ls", "Bash(printf:*)");
        Assert.True(Classify("git push origin main; ls", "Bash(git push:*)").IsKnownRead);
    }

    [Fact] // case 12
    public void A_file_with_the_name_of_a_wrapper_is_not_the_wrapper()
    {
        AssertHuman("unclear", "../other/nohup ls");
        AssertHuman("unclear", "./src/timeout 5 ls");
        AssertHuman("unclear", "nohup ./src/nice ls");
        AssertHuman("unclear", "./src/command ls");
        AssertLead("/usr/bin/nohup ls");
        AssertHuman("push", "/usr/bin/env CI=1 git push");
    }

    [Fact] // case 13
    public void For_env_any_word_with_an_equals_sign_is_a_variable()
    {
        AssertHuman("unclear", "env x.y=./a dropdb prod");
        AssertHuman("unclear", "env x-y=1 ls");
        AssertHuman("unclear", "env =x ls");
        AssertLead("env CI=1 ls");
    }
}
