using AgentTeam.Cli.Console.Profiles;

namespace AgentTeam.Cli.Tests.Console.Profiles;

/// <summary>006 T045: built-in and custom profiles (contracts/profiles.md).</summary>
public sealed class ProfileStoreTests : IDisposable
{
    readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    ProfileStore Store() => new(dirs.DataDir);

    static AgentProfile Custom(string name = "copilot-dev") => new()
    {
        Name = name,
        Role = "dev",
        Cli = "copilot",
        Permissions = "edits",
        StartingPrompt = "Join the team.",
    };

    [Fact]
    public void The_built_in_profiles_are_dev_tester_reviewer_and_lead_and_valid()
    {
        var profiles = ProfileStore.BuiltIn();

        Assert.Equal(["dev", "tester", "reviewer", "lead"], profiles.Select(p => p.Name));
        Assert.All(profiles, p =>
        {
            Assert.True(p.BuiltIn);
            Assert.Empty(p.Validate());
            Assert.Equal("claude", p.Cli);
        });
    }

    [Fact]
    public void The_built_in_permissions_and_allow_lists_are_those_of_the_contract()
    {
        var by = ProfileStore.BuiltIn().ToDictionary(p => p.Name);
        string[] gitRead = ["Bash(git status:*)", "Bash(git diff:*)", "Bash(git log:*)", "Bash(git show:*)"];

        Assert.Equal(("edits", "dev"), (by["dev"].Permissions, by["dev"].Role));
        Assert.Equal(["Bash(dotnet build:*)", "Bash(dotnet test:*)", "Bash(git status:*)", "Bash(git diff:*)", "Bash(git add:*)", "Bash(git commit:*)"], by["dev"].Allow);
        Assert.Equal("edits", by["tester"].Permissions);
        Assert.Equal(["Bash(./scripts/check.sh:*)", "Bash(dotnet test:*)", .. gitRead], by["tester"].Allow);
        Assert.Equal("readonly", by["reviewer"].Permissions);
        Assert.Equal(gitRead, by["reviewer"].Allow);
        Assert.Equal("ask", by["lead"].Permissions);
        Assert.Empty(by["lead"].Allow);
    }

    [Fact]
    public void The_built_in_starting_prompts_are_a_snapshot()
    {
        var prompts = ProfileStore.BuiltIn().ToDictionary(p => p.Name, p => p.StartingPrompt);

        Assert.Equal("Join the team with your agent name and the role dev, then read TEAM.md in your working folder and follow it. Wait for a task from the lead: take only tasks assigned to you, commit on your own branch and never push.", prompts["dev"]);
        Assert.Equal("Join the team with your agent name and the role tester, then read TEAM.md in your working folder and follow it. Verify each handoff you receive, report every bug as a message to the sender, and never push.", prompts["tester"]);
        Assert.Equal("Join the team with your agent name and the role reviewer, then read TEAM.md in your working folder and follow it. Review the branches named in the messages you receive, answer with your findings, and never edit files.", prompts["reviewer"]);
        Assert.Equal("Join the team with your agent name and the role lead, then read TEAM.md in your working folder and follow it. Plan with the human, split the work into tasks for the agents, and never push.", prompts["lead"]);
    }

    [Fact]
    public void Without_a_profiles_file_only_the_built_in_ones_are_offered()
    {
        var list = Store().List();

        Assert.Equal(4, list.Profiles.Count);
        Assert.Null(list.Error);
    }

    [Fact]
    public void A_saved_custom_profile_is_listed_after_the_built_in_ones_and_the_file_is_owner_only()
    {
        Assert.Empty(Store().Save(Custom()));

        var list = Store().List();

        Assert.Equal("copilot-dev", list.Profiles[^1].Name);
        Assert.False(list.Profiles[^1].BuiltIn);
        Assert.Contains("\"copilot-dev\"", File.ReadAllText(Store().FilePath), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Store().FilePath));
        }
    }

    [Fact]
    public void Saving_again_replaces_and_delete_removes()
    {
        Store().Save(Custom());
        Store().Save(Custom() with { Description = "second" });

        Assert.Equal("second", Assert.Single(Store().ReadCustom().Profiles).Description);
        Assert.True(Store().Delete("copilot-dev"));
        Assert.False(Store().Delete("copilot-dev"));
        Assert.Empty(Store().ReadCustom().Profiles);
    }

    [Fact]
    public void Built_in_names_are_reserved_and_read_only()
    {
        var errors = Store().Save(Custom("dev"));

        Assert.Contains(errors, e => e.Contains("built-in", StringComparison.Ordinal));
        Assert.False(File.Exists(Store().FilePath));
        Assert.False(Store().Delete("dev"));
        Assert.Equal(4, Store().List().Profiles.Count);
    }

    [Fact]
    public void An_invalid_profile_is_not_saved()
    {
        Assert.NotEmpty(Store().Save(Custom() with { StartingPrompt = "" }));

        Assert.False(File.Exists(Store().FilePath));
    }

    [Fact]
    public void A_broken_file_offers_no_custom_profile_and_reports_why_but_keeps_the_built_in_ones()
    {
        Directory.CreateDirectory(dirs.DataDir);
        File.WriteAllText(Store().FilePath, "{ not json");

        var list = Store().List();

        Assert.Equal(4, list.Profiles.Count);
        Assert.Contains("not valid JSON", list.Error, StringComparison.Ordinal);
        Assert.Equal("{ not json", File.ReadAllText(Store().FilePath)); // left alone for the human to fix
    }

    [Fact]
    public void One_invalid_custom_profile_hides_the_custom_ones_and_is_reported()
    {
        Directory.CreateDirectory(dirs.DataDir);
        File.WriteAllText(Store().FilePath, """
            {"version":1,"profiles":[
              {"name":"good","role":"dev","cli":"claude","startingPrompt":"x"},
              {"name":"bad","role":"dev","cli":"claude","permissions":"trusted","startingPrompt":"x"}]}
            """);

        var list = Store().List();

        Assert.Equal(4, list.Profiles.Count);
        Assert.Contains("acceptRisk", list.Error, StringComparison.Ordinal);
    }
}
