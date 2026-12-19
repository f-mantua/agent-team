using AgentTeam.Cli.Console.Profiles;
using AgentTeam.Cli.Runner;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Tests.Console.Profiles;

/// <summary>006 T044: a profile makes a valid agents.json entry and is validated by the same rules.</summary>
public sealed class AgentProfileTests : IDisposable
{
    readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    static AgentProfile Profile() => new()
    {
        Name = "copilot-dev",
        Description = "Copilot developer",
        Role = "dev",
        Cli = "copilot",
        Permissions = "edits",
        Allow = ["shell(dotnet build:*)"],
        MaxTurnsPerHour = 10,
        StartingPrompt = "Join the team as a developer.",
    };

    [Fact]
    public void A_valid_profile_has_no_errors_and_its_entry_passes_the_agents_file_validation()
    {
        var profile = Profile();
        Assert.Empty(profile.Validate());
        var workdir = Directory.CreateDirectory(Path.Combine(dirs.Project, "..", "wt")).FullName;
        var entry = profile.ToAgentEntry("dev-2", "../wt");

        var specs = AgentsFile.Parse(new System.Text.Json.Nodes.JsonObject
        {
            ["version"] = 1,
            ["agents"] = new System.Text.Json.Nodes.JsonArray(entry),
        }, dirs.Project, "test");

        var spec = Assert.Single(specs);
        Assert.Equal(("dev-2", "dev", "copilot", PermissionProfile.Edits, 10), (spec.Name, spec.Role, spec.Cli, spec.Permissions, spec.MaxTurnsPerHour));
        Assert.Equal(["shell(dotnet build:*)"], spec.Allow);
        Assert.Equal(Path.GetFullPath(workdir), spec.Workdir);
    }

    [Fact]
    public void The_entry_leaves_out_what_belongs_to_the_profile_only()
    {
        var entry = Profile().ToAgentEntry("dev-2", null);

        Assert.Equal(["name", "role", "cli", "permissions", "allow", "maxTurnsPerHour"], entry.Select(p => p.Key));
    }

    [Fact]
    public void Trusted_without_accept_risk_is_invalid_and_with_it_is_valid()
    {
        var trusted = Profile() with { Permissions = "trusted" };

        Assert.Contains(trusted.Validate(), e => e.Contains("acceptRisk", StringComparison.Ordinal));
        Assert.Empty((trusted with { AcceptRisk = true }).Validate());
    }

    [Theory]
    [InlineData("Bad Name")]
    [InlineData("")]
    [InlineData("UPPER")]
    public void The_name_follows_the_agent_name_rules(string name) =>
        Assert.NotEmpty((Profile() with { Name = name }).Validate());

    [Fact]
    public void The_description_is_at_most_200_characters()
    {
        Assert.Empty((Profile() with { Description = new string('x', 200) }).Validate());
        Assert.NotEmpty((Profile() with { Description = new string('x', 201) }).Validate());
    }

    [Fact]
    public void The_starting_prompt_is_1_to_8_KiB()
    {
        Assert.NotEmpty((Profile() with { StartingPrompt = "" }).Validate());
        Assert.NotEmpty((Profile() with { StartingPrompt = "  " }).Validate());
        Assert.Empty((Profile() with { StartingPrompt = new string('x', 8192) }).Validate());
        Assert.NotEmpty((Profile() with { StartingPrompt = new string('x', 8193) }).Validate());
    }

    [Theory]
    [InlineData("cli", "gemini")]
    [InlineData("permissions", "root")]
    public void Agent_fields_are_checked_like_in_agents_json(string field, string value)
    {
        var profile = field == "cli" ? Profile() with { Cli = value } : Profile() with { Permissions = value };

        Assert.NotEmpty(profile.Validate());
    }

    [Fact]
    public void Limits_outside_the_agents_json_ranges_are_invalid() =>
        Assert.NotEmpty((Profile() with { MaxTurnsPerHour = 601 }).Validate());

    [Fact]
    public void Only_edits_and_trusted_need_an_explicit_grant()
    {
        Assert.True(Profile().NeedsGrant);
        Assert.True((Profile() with { Permissions = "trusted" }).NeedsGrant);
        Assert.False((Profile() with { Permissions = "ask" }).NeedsGrant);
        Assert.False((Profile() with { Permissions = "readonly" }).NeedsGrant);
    }
}
