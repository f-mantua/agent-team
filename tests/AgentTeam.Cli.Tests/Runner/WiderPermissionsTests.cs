using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>T-9 (T090b): an agent that edits agents.json must not silently gain permissions at the next up/restart.</summary>
public class WiderPermissionsTests
{
    static readonly string Work = Path.Combine(Path.GetTempPath(), "work");

    static AgentSpec Spec(PermissionProfile profile = PermissionProfile.Ask, bool acceptRisk = false, string[]? allow = null,
        string[]? deny = null, string? model = null, string cli = "claude", string? workdir = null) => new()
    {
        Name = "tester", Role = "tester", Cli = cli, Workdir = workdir ?? Work,
        Permissions = profile, AcceptRisk = acceptRisk, Allow = allow ?? [], Deny = deny ?? [], Model = model,
    };

    [Fact]
    public void Granted_permissions_are_taken_from_the_agent_as_started()
    {
        var granted = GrantedPermissions.From(Spec(PermissionProfile.Edits, true, ["Bash(npm:*)"], ["Bash(git push:*)"], "opus"));

        Assert.Equal(PermissionProfile.Edits, granted.Permissions);
        Assert.True(granted.AcceptRisk);
        Assert.Equal(["Bash(npm:*)"], granted.Allow);
        Assert.Equal(["Bash(git push:*)"], granted.Deny);
        Assert.Equal("opus", granted.Model);
        Assert.Equal("claude", granted.Cli);
        Assert.Equal(Work, granted.Workdir);
    }

    [Fact]
    public void A_workdir_that_is_the_same_or_inside_the_granted_one_is_not_wider()
    {
        var granted = GrantedPermissions.From(Spec());

        Assert.Empty(WiderPermissions.Changes(granted, Spec(workdir: Work)));
        Assert.Empty(WiderPermissions.Changes(granted, Spec(workdir: Work + Path.DirectorySeparatorChar)));
        Assert.Empty(WiderPermissions.Changes(granted, Spec(workdir: Path.Combine(Work, "shop", "api"))));
    }

    [Fact]
    public void A_workdir_outside_the_granted_one_is_wider()
    {
        var granted = GrantedPermissions.From(Spec(workdir: Path.Combine(Work, "shop")));

        Assert.Equal([$"workdir {Path.Combine(Work, "shop")} -> {Work}"], WiderPermissions.Changes(granted, Spec(workdir: Work)));
        Assert.Single(WiderPermissions.Changes(granted, Spec(workdir: Path.Combine(Work, "other"))));
        // A sibling whose name starts with the granted one is not inside it.
        Assert.Single(WiderPermissions.Changes(granted, Spec(workdir: Path.Combine(Work, "shop2"))));
    }

    [Fact]
    public void A_cli_change_is_wider()
    {
        Assert.Equal(["cli claude -> copilot"], WiderPermissions.Changes(GrantedPermissions.From(Spec()), Spec(cli: "copilot")));
    }

    [Fact]
    public void A_state_without_granted_permissions_is_wider_but_no_state_is_a_first_start()
    {
        var state = new RunnerState
        {
            Agent = "tester", ProjectId = "01P", Cli = "claude", Pid = 1, State = RunnerStatus.Stopped,
            Since = DateTimeOffset.UtcNow, SessionId = "s",
        };

        Assert.Equal(["permissions of the last start not recorded"], WiderPermissions.ForStart(state, Work, Spec()));
        Assert.Empty(WiderPermissions.ForStart(state with { GrantedPermissions = GrantedPermissions.From(Spec()) }, Work, Spec()));
    }

    [Fact]
    public void A_first_start_with_no_more_than_the_defaults_needs_no_confirmation()
    {
        // Architect (HOTFIX-005 5): defaults = ask, nothing allowed, workdir inside the project. Narrower is fine too.
        Assert.Empty(WiderPermissions.ForStart(null, Work, Spec()));
        Assert.Empty(WiderPermissions.ForStart(null, Work, Spec(workdir: Path.Combine(Work, "api"))));
        Assert.Empty(WiderPermissions.ForStart(null, Work, Spec(PermissionProfile.ReadOnly, deny: ["Bash(rm:*)"])));
    }

    [Fact]
    public void A_first_start_with_more_than_the_defaults_shows_all_of_it()
    {
        // Both folders under this test's own root, each in a repository of its own (a .git folder): no repository of the
        // machine (a stray /tmp/.git, a checkout holding the temp folder) can make them one project.
        using var dirs = new TempDirs();
        var project = Path.Combine(dirs.Root, "project");
        var outside = Path.Combine(dirs.Root, "elsewhere");
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        Directory.CreateDirectory(Path.Combine(outside, ".git"));

        Assert.Equal(
            ["first start: permissions trusted", "first start: acceptRisk true", $"first start: workdir {outside} (outside the project)",
             "first start: allow Bash(rm:*)", "first start: allow WebFetch"],
            WiderPermissions.ForStart(null, project, Spec(PermissionProfile.Trusted, true, ["Bash(rm:*)", "WebFetch"], ["Bash(git push:*)"], workdir: outside)));
        Assert.Equal(["first start: permissions edits"], WiderPermissions.ForStart(null, project, Spec(PermissionProfile.Edits, workdir: project)));
    }

    static void Git(string cwd, params string[] args)
    {
        var info = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in (string[])["-c", "user.name=t", "-c", "user.email=t@t", "-c", "init.defaultBranch=main", .. args])
            info.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(info)!;
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {p.StandardError.ReadToEnd()}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shared_parent_must_be_a_real_checkout_to_skip_confirmation(bool initialized)
    {
        using var dirs = new TempDirs();
        var project = Directory.CreateDirectory(Path.Combine(dirs.Root, "project")).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(dirs.Root, "elsewhere")).FullName;
        if (initialized) Git(dirs.Root, "init", "-q");
        else Directory.CreateDirectory(Path.Combine(dirs.Root, ".git"));

        var changes = WiderPermissions.ForStart(null, project, Spec(workdir: outside));
        if (initialized) Assert.Empty(changes);
        else Assert.Equal([$"first start: workdir {outside} (outside the project)"], changes);
    }

    [Fact]
    public void A_first_start_in_a_git_worktree_of_the_project_s_repository_counts_as_inside()
    {
        // PR #15 review 5: this team's layout (../agent-team-review beside the repository) must not ask at every first start.
        using var dirs = new TempDirs();
        var repo = Directory.CreateDirectory(Path.Combine(dirs.Root, "repo")).FullName;
        Git(repo, "init", "-q");
        Git(repo, "commit", "-q", "--allow-empty", "-m", "init");
        var worktree = Path.Combine(dirs.Root, "repo-review");
        Git(repo, "worktree", "add", "-q", "--detach", worktree);
        var other = Directory.CreateDirectory(Path.Combine(dirs.Root, "other")).FullName;
        Git(other, "init", "-q");
        Git(other, "commit", "-q", "--allow-empty", "-m", "init");
        var otherTree = Path.Combine(dirs.Root, "other-wt");
        Git(other, "worktree", "add", "-q", "--detach", otherTree);

        Assert.Empty(WiderPermissions.ForStart(null, repo, Spec(workdir: worktree)));
        Assert.Empty(WiderPermissions.ForStart(null, repo, Spec(workdir: Path.Combine(worktree, "src"))));
        Assert.Single(WiderPermissions.ForStart(null, repo, Spec(workdir: otherTree)));
        Assert.Single(WiderPermissions.ForStart(null, repo, Spec(workdir: dirs.Root)));
    }

    [Fact]
    public void A_dot_git_file_pointing_at_a_worktree_it_is_not_does_not_count()
    {
        // The agent could write a .git file in any folder: the repository's back-link must name that folder.
        using var dirs = new TempDirs();
        var repo = Directory.CreateDirectory(Path.Combine(dirs.Root, "repo")).FullName;
        Git(repo, "init", "-q");
        Git(repo, "commit", "-q", "--allow-empty", "-m", "init");
        var worktree = Path.Combine(dirs.Root, "repo-review");
        Git(repo, "worktree", "add", "-q", "--detach", worktree);
        var forged = Directory.CreateDirectory(Path.Combine(dirs.Root, "home")).FullName;
        File.Copy(Path.Combine(worktree, ".git"), Path.Combine(forged, ".git"));

        Assert.Single(WiderPermissions.ForStart(null, repo, Spec(workdir: forged)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_symlink_to_another_checkouts_dot_git_does_not_grant_access(bool linkedWorktree)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links needs privileges on Windows.");
        using var dirs = new TempDirs();
        Git(dirs.Project, "init", "-q");
        var outside = dirs.NewDir("outside");
        var marker = Path.Combine(outside, ".git");
        if (linkedWorktree)
        {
            Git(dirs.Project, "commit", "-q", "--allow-empty", "-m", "init");
            var tree = Path.Combine(dirs.Root, "tree");
            Git(dirs.Project, "worktree", "add", "-q", "--detach", tree);
            File.CreateSymbolicLink(marker, Path.Combine(tree, ".git"));
        }
        else
        {
            Directory.CreateSymbolicLink(marker, Path.Combine(dirs.Project, ".git"));
        }

        Assert.Single(WiderPermissions.ForStart(null, dirs.Project, Spec(workdir: outside)));
    }

    [Fact]
    public void A_HEAD_with_spaces_before_ref_does_not_identify_a_repository()
    {
        using var dirs = new TempDirs();
        Git(dirs.Root, "init", "-q");
        File.WriteAllText(Path.Combine(dirs.Root, ".git", "HEAD"), "  ref: refs/heads/main\n");
        Assert.Single(WiderPermissions.ForStart(null, dirs.Project, Spec(workdir: dirs.NewDir("outside"))));
    }

    /// <summary>What git needs to take a folder for a repository; without one of them it goes on looking above.</summary>
    [Theory]
    [InlineData()]
    [InlineData("objects", "refs")]
    [InlineData("HEAD", "refs")]
    [InlineData("HEAD", "objects")]
    [InlineData("HEAD=nonsense", "objects", "refs")]
    public void A_dot_git_folder_that_is_no_repository_does_not_count(params string[] content)
    {
        // T-82: an empty /tmp/.git made every folder below /tmp the same repository.
        using var dirs = new TempDirs();
        var git = Directory.CreateDirectory(Path.Combine(dirs.Root, ".git")).FullName;
        foreach (var name in content)
        {
            if (name.StartsWith("HEAD", StringComparison.Ordinal))
            {
                File.WriteAllText(Path.Combine(git, "HEAD"), name == "HEAD" ? "ref: refs/heads/main\n" : "nonsense\n");
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(git, name));
            }
        }
        var other = dirs.NewDir("other");

        Assert.False(WiderPermissions.InWorktreeOfSameRepository(other, dirs.Project));
        Assert.Contains("outside the project", Assert.Single(WiderPermissions.ForStart(null, dirs.Project, Spec(workdir: other))), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // HEAD holds the hash of a commit
    public void Two_folders_of_one_real_repository_count_also_with_an_empty_dot_git_between(bool detached)
    {
        using var dirs = new TempDirs();
        Git(dirs.Root, "init", "-q");
        Git(dirs.Root, "commit", "-q", "--allow-empty", "-m", "init");
        if (detached)
        {
            Git(dirs.Root, "checkout", "-q", "--detach");
        }
        Directory.CreateDirectory(Path.Combine(dirs.Project, ".git"));

        Assert.True(WiderPermissions.InWorktreeOfSameRepository(dirs.NewDir("other"), dirs.Project));
    }

    [Theory]
    [InlineData(PermissionProfile.ReadOnly, PermissionProfile.Ask)]
    [InlineData(PermissionProfile.Ask, PermissionProfile.Edits)]
    [InlineData(PermissionProfile.Edits, PermissionProfile.Trusted)]
    [InlineData(PermissionProfile.ReadOnly, PermissionProfile.Trusted)]
    public void A_higher_profile_is_wider(PermissionProfile from, PermissionProfile to)
    {
        var changes = WiderPermissions.Changes(GrantedPermissions.From(Spec(from)), Spec(to));

        Assert.Equal([$"permissions {from.ToString().ToLowerInvariant()} -> {to.ToString().ToLowerInvariant()}"], changes);
    }

    [Theory]
    [InlineData(PermissionProfile.Trusted, PermissionProfile.Edits)]
    [InlineData(PermissionProfile.Edits, PermissionProfile.Ask)]
    [InlineData(PermissionProfile.Ask, PermissionProfile.ReadOnly)]
    [InlineData(PermissionProfile.Ask, PermissionProfile.Ask)]
    public void A_lower_or_equal_profile_is_not_wider(PermissionProfile from, PermissionProfile to)
    {
        Assert.Empty(WiderPermissions.Changes(GrantedPermissions.From(Spec(from)), Spec(to)));
    }

    [Fact]
    public void Accept_risk_turning_true_is_wider_and_turning_false_is_not()
    {
        Assert.Equal(["acceptRisk false -> true"], WiderPermissions.Changes(GrantedPermissions.From(Spec()), Spec(acceptRisk: true)));
        Assert.Empty(WiderPermissions.Changes(GrantedPermissions.From(Spec(acceptRisk: true)), Spec()));
    }

    [Fact]
    public void A_new_allow_rule_is_wider_a_removed_one_is_not()
    {
        var granted = GrantedPermissions.From(Spec(allow: ["Bash(npm:*)", "Read"]));

        Assert.Equal(["allow + Bash(rm:*)"], WiderPermissions.Changes(granted, Spec(allow: ["Read", "Bash(rm:*)", "Bash(npm:*)"])));
        Assert.Empty(WiderPermissions.Changes(granted, Spec(allow: ["Read"])));
    }

    [Fact]
    public void A_removed_deny_rule_is_wider_a_new_one_is_not()
    {
        var granted = GrantedPermissions.From(Spec(deny: ["Bash(git push:*)", "Bash(rm:*)"]));

        Assert.Equal(["deny - Bash(git push:*)"], WiderPermissions.Changes(granted, Spec(deny: ["Bash(rm:*)"])));
        Assert.Empty(WiderPermissions.Changes(granted, Spec(deny: ["Bash(rm:*)", "Bash(git push:*)", "WebFetch"])));
    }

    [Fact]
    public void A_model_change_alone_is_not_wider()
    {
        Assert.Empty(WiderPermissions.Changes(GrantedPermissions.From(Spec(model: "sonnet")), Spec(model: "opus")));
    }

    [Fact]
    public void Every_widening_is_listed_in_a_stable_order()
    {
        var granted = GrantedPermissions.From(Spec(PermissionProfile.Ask, false, ["Read"], ["Bash(git push:*)", "WebFetch"]));

        var changes = WiderPermissions.Changes(granted,
            Spec(PermissionProfile.Trusted, true, ["Read", "Bash(rm:*)", "Bash(curl:*)"], []));

        Assert.Equal([
            "permissions ask -> trusted",
            "acceptRisk false -> true",
            "allow + Bash(rm:*)",
            "allow + Bash(curl:*)",
            "deny - Bash(git push:*)",
            "deny - WebFetch",
        ], changes);
    }

    [Fact]
    public void No_granted_permissions_means_a_first_start_which_is_not_wider()
    {
        Assert.Empty(WiderPermissions.Changes(null, Spec(PermissionProfile.Trusted, true)));
    }

    /// <summary>A real folder tree under the temp folder, deleted at the end.</summary>
    sealed class Tree : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("wider-").FullName;

        public string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([Root, .. parts])).FullName;

        public string Link(string name, string target)
        {
            var path = Path.Combine(Root, name);
            if (Directory.Exists(path))
            {
                Directory.Delete(path);
            }
            Directory.CreateSymbolicLink(path, target);
            return path;
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    [Fact]
    public void A_workdir_through_a_link_that_leads_outside_the_granted_one_is_wider()
    {
        // T-9 QA: workdir/escape -> parent of the granted folder; GetFullPath alone does not resolve links.
        using var tree = new Tree();
        var work = tree.Dir("work");
        var escape = Path.Combine(work, "escape");
        Directory.CreateSymbolicLink(escape, tree.Root);
        var granted = GrantedPermissions.From(Spec(workdir: work));

        Assert.Equal([$"workdir {work} -> {escape}"], WiderPermissions.Changes(granted, Spec(workdir: escape)));
        Assert.Single(WiderPermissions.Changes(granted, Spec(workdir: Path.Combine(escape, "work", "..", "other"))));
    }

    [Fact]
    public void A_workdir_through_a_link_that_stays_inside_the_granted_one_is_not_wider()
    {
        using var tree = new Tree();
        var work = tree.Dir("work");
        var api = tree.Dir("work", "shop", "api");
        var link = Path.Combine(work, "api-link");
        Directory.CreateSymbolicLink(link, api);
        var granted = GrantedPermissions.From(Spec(workdir: work));

        Assert.Empty(WiderPermissions.Changes(granted, Spec(workdir: link)));
    }

    [Fact]
    public void The_granted_workdir_is_recorded_resolved_so_a_retargeted_link_is_wider()
    {
        // Started in current -> a; the agent then points current at b: same workdir string, another folder.
        using var tree = new Tree();
        var a = tree.Dir("a");
        var b = tree.Dir("b");
        var current = tree.Link("current", a);
        var granted = GrantedPermissions.From(Spec(workdir: current));
        Assert.Equal(a, granted.Workdir);

        tree.Link("current", b);

        Assert.Equal([$"workdir {a} -> {current}"], WiderPermissions.Changes(granted, Spec(workdir: current)));
    }

    [Fact]
    public void Folder_names_that_differ_only_in_case_are_different_folders_except_on_Windows()
    {
        // PR #14 review (item 5): macOS volumes can be case-sensitive; only Windows compares without case.
        var granted = GrantedPermissions.From(Spec(workdir: Path.Combine(Work, "repo")));

        var changes = WiderPermissions.Changes(granted, Spec(workdir: Path.Combine(Work, "Repo")));

        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(changes);
        }
        else
        {
            Assert.Single(changes);
        }
    }

    [Fact]
    public void The_stored_granted_workdir_is_not_resolved_again()
    {
        // PR #14 review (item 6): the granted folder later replaced by a link to the outside moves nothing.
        using var tree = new Tree();
        var work = tree.Dir("work");
        var outside = tree.Dir("outside");
        var granted = GrantedPermissions.From(Spec(workdir: work));
        Directory.Delete(work);
        Directory.CreateSymbolicLink(work, outside);

        Assert.Equal([$"workdir {work} -> {work}"], WiderPermissions.Changes(granted, Spec(workdir: work)));
    }

    [Fact]
    public void Links_are_resolved_before_dot_dot_like_the_operating_system_does()
    {
        // PR #14 review (item 7): work/escape -> jump/.. with work/jump -> outside/nested is outside, not work.
        using var tree = new Tree();
        var work = tree.Dir("work");
        var nested = tree.Dir("outside", "nested");
        Directory.CreateSymbolicLink(Path.Combine(work, "jump"), nested);
        var escape = Path.Combine(work, "escape");
        Directory.CreateSymbolicLink(escape, Path.Combine("jump", ".."));
        var granted = GrantedPermissions.From(Spec(workdir: work));

        Assert.Equal(Path.Combine(tree.Root, "outside"), WiderPermissions.RealPath(escape));
        Assert.Single(WiderPermissions.Changes(granted, Spec(workdir: escape)));
        Assert.Single(WiderPermissions.Changes(granted, Spec(workdir: Path.Combine(work, "jump", ".."))));
    }

    [Fact]
    public void A_folder_inside_a_granted_root_is_not_wider()
    {
        // PR #14 second review (item 9): the root keeps its separator, so the prefix must not become '//' or 'C:\\'.
        var root = Path.GetPathRoot(Work)!;
        var granted = GrantedPermissions.From(Spec(workdir: root));

        Assert.Equal(root, granted.Workdir);
        Assert.Empty(WiderPermissions.Changes(granted, Spec(workdir: Work)));
        Assert.Empty(WiderPermissions.Changes(granted, Spec(workdir: root)));
    }
}
