using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>010 (T012, T014): `delegation` in agents.json, and which of its changes the human must confirm.</summary>
public class DelegationSettingsTests
{
    static readonly string Project = Path.Combine(Path.GetTempPath(), "work");

    /// <summary>One agent, with these `delegation` objects for the project and for the agent (null = absent).</summary>
    static AgentSpec Load(string? project = null, string? agent = null, string cli = "claude")
    {
        var defaults = project is null ? "{}" : $$"""{ "delegation": {{project}} }""";
        var own = agent is null ? "" : $$""", "delegation": {{agent}}""";
        var json = $$"""{ "version": 1, "defaults": {{defaults}}, "agents": [ { "name": "a", "role": "dev", "cli": "{{cli}}"{{own}} } ] }""";
        return Assert.Single(AgentsFile.Parse(JsonNode.Parse(json)!, Project, "agents.json"));
    }

    static string? RefusedField(string? project, string? agent, string cli = "claude")
    {
        var ex = Assert.Throws<CliException>(() => Load(project, agent, cli));
        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        return (string?)ex.Details?["field"];
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("{}", "{}")]
    public void Without_settings_both_routes_are_off_and_the_limits_are_the_contract_s(string? project, string? agent)
    {
        var d = Load(project, agent).Delegation;

        Assert.False(d.Lead);
        Assert.False(d.Autopilot);
        Assert.Equal(5, d.LeadTimeoutMinutes);
        Assert.Equal(30, d.UndoSeconds);
        Assert.Empty(d.Commands);
        Assert.Equal(["push", "delete-outside", "secrets", "network", "wider-permissions"], d.Escalate);
        Assert.Empty(d.Categories);
    }

    [Fact]
    public void The_contract_example_loads()
    {
        var d = Load("""
            { "lead": true, "autopilot": true, "leadTimeoutMinutes": 7, "undoSeconds": 45,
              "commands": ["dotnet  build", "./scripts/check.sh"],
              "escalate": ["push", "delete-outside", "secrets", "network", "wider-permissions", "database"],
              "categories": { "database": ["psql", "sqlite3"], "deploy": ["./scripts/deploy.sh"] } }
            """, """{ "autopilot": false, "escalateAlso": ["deploy"] }""").Delegation;

        Assert.True(d.Lead);
        Assert.False(d.Autopilot);
        Assert.Equal(7, d.LeadTimeoutMinutes);
        Assert.Equal(45, d.UndoSeconds);
        Assert.Equal(["dotnet build", "./scripts/check.sh"], d.Commands);
        Assert.Equal(["push", "delete-outside", "secrets", "network", "wider-permissions", "database", "deploy"], d.Escalate);
        Assert.Equal(["psql", "sqlite3"], d.Categories["database"]);
        Assert.Equal(["./scripts/deploy.sh"], d.Categories["deploy"]);
    }

    [Fact]
    public void An_agent_can_turn_a_route_on_for_itself_only()
    {
        Assert.True(Load(null, """{ "lead": true }""").Delegation.Lead);
        Assert.False(Load("""{ "lead": true }""", """{ "lead": false }""").Delegation.Lead);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""["push"]""")]
    public void Wider_permissions_is_always_escalated(string escalate) =>
        Assert.Contains("wider-permissions", Load($$"""{ "escalate": {{escalate}} }""").Delegation.Escalate);

    [Fact]
    public void An_agent_can_add_back_a_category_the_project_removed_and_nothing_is_listed_twice() =>
        Assert.Equal(["push", "wider-permissions", "network"],
            Load("""{ "escalate": ["push", "push"] }""", """{ "escalateAlso": ["network", "push"] }""").Delegation.Escalate);

    [Theory]
    // types and unknown names
    [InlineData("5", null, "defaults.delegation")]
    [InlineData(null, "[]", "agents[0].delegation")]
    [InlineData("""{ "leed": true }""", null, "defaults.delegation.leed")]
    [InlineData("""{ "lead": "yes" }""", null, "defaults.delegation.lead")]
    [InlineData(null, """{ "autopilot": 1 }""", "agents[0].delegation.autopilot")]
    // ranges: no value turns the undo window off
    [InlineData("""{ "leadTimeoutMinutes": 0 }""", null, "defaults.delegation.leadTimeoutMinutes")]
    [InlineData("""{ "leadTimeoutMinutes": 61 }""", null, "defaults.delegation.leadTimeoutMinutes")]
    [InlineData("""{ "undoSeconds": 0 }""", null, "defaults.delegation.undoSeconds")]
    [InlineData("""{ "undoSeconds": 9 }""", null, "defaults.delegation.undoSeconds")]
    [InlineData("""{ "undoSeconds": 601 }""", null, "defaults.delegation.undoSeconds")]
    // project only: an agent cannot remove a category, define one or change the limits
    [InlineData(null, """{ "escalate": [] }""", "agents[0].delegation.escalate")]
    [InlineData(null, """{ "categories": {} }""", "agents[0].delegation.categories")]
    [InlineData(null, """{ "commands": ["make"] }""", "agents[0].delegation.commands")]
    [InlineData(null, """{ "undoSeconds": 10 }""", "agents[0].delegation.undoSeconds")]
    [InlineData(null, """{ "leadTimeoutMinutes": 5 }""", "agents[0].delegation.leadTimeoutMinutes")]
    // agent only
    [InlineData("""{ "escalateAlso": ["push"] }""", null, "defaults.delegation.escalateAlso")]
    // categories
    [InlineData("""{ "escalate": ["push", "pushh"] }""", null, "defaults.delegation.escalate[1]")]
    [InlineData(null, """{ "escalateAlso": ["deploy"] }""", "agents[0].delegation.escalateAlso[0]")]
    [InlineData("""{ "categories": [] }""", null, "defaults.delegation.categories")]
    [InlineData("""{ "categories": { "push": ["make"] } }""", null, "defaults.delegation.categories.push")]
    [InlineData("""{ "categories": { "unclear": ["make"] } }""", null, "defaults.delegation.categories.unclear")]
    [InlineData("""{ "categories": { "My Db": ["psql"] } }""", null, "defaults.delegation.categories.My Db")]
    [InlineData("""{ "categories": { "db": [] } }""", null, "defaults.delegation.categories.db")]
    [InlineData("""{ "categories": { "db": null } }""", null, "defaults.delegation.categories.db")]
    [InlineData("""{ "categories": { "db": ["psql *"] } }""", null, "defaults.delegation.categories.db[0]")]
    // command prefixes are plain words
    [InlineData("""{ "commands": ["make", "npm run *"] }""", null, "defaults.delegation.commands[1]")]
    [InlineData("""{ "commands": ["make && rm x"] }""", null, "defaults.delegation.commands[0]")]
    [InlineData("""{ "commands": ["echo $HOME"] }""", null, "defaults.delegation.commands[0]")]
    [InlineData("""{ "commands": ["echo 'a b'"] }""", null, "defaults.delegation.commands[0]")]
    [InlineData("""{ "commands": ["make\nrm"] }""", null, "defaults.delegation.commands[0]")]
    [InlineData("""{ "commands": [" "] }""", null, "defaults.delegation.commands[0]")]
    public void Wrong_settings_are_refused_naming_the_field(string? project, string? agent, string field) =>
        Assert.Equal(field, RefusedField(project, agent));

    [Theory]
    [InlineData("""{ "lead": true }""", null)]
    [InlineData(null, """{ "lead": true }""")]
    [InlineData(null, """{ "autopilot": true }""")]
    public void A_codex_agent_is_refused_with_a_route_on(string? project, string? agent)
    {
        var ex = Assert.Throws<CliException>(() => Load(project, agent, "codex"));

        Assert.Equal("agents[0].delegation", (string?)ex.Details?["field"]);
        Assert.Contains("codex cannot ask for permission during a turn", ex.Message);
    }

    [Fact]
    public void A_codex_agent_loads_when_its_own_settings_turn_the_routes_off() =>
        Assert.False(Load("""{ "lead": true, "autopilot": true }""", """{ "lead": false, "autopilot": false }""", "codex").Delegation.Lead);

    [Fact]
    public void The_settings_survive_the_runner_s_files()
    {
        var spec = Load("""{ "lead": true, "undoSeconds": 45, "commands": ["make"], "escalate": ["db"], "categories": { "db": ["psql"] } }""");

        var read = JsonSerializer.Deserialize<AgentSpec>(JsonSerializer.Serialize(spec, TeamJson.Options), TeamJson.Options)!.Delegation;

        Assert.True(read.Lead);
        Assert.Equal(45, read.UndoSeconds);
        Assert.Equal(["make"], read.Commands);
        Assert.Equal(["db", "wider-permissions"], read.Escalate);
        Assert.Equal(["psql"], read.Categories["db"]);
    }

    // T014: what the human must confirm (FR-026)

    const string Base = """
        { "lead": true, "undoSeconds": 60, "commands": ["make"], "escalate": ["push", "network", "db"],
          "categories": { "db": ["psql", "sqlite3"], "deploy": ["./deploy.sh"] } }
        """;

    static IReadOnlyList<string> Changes(string from, string to, string? agentFrom = null, string? agentTo = null) =>
        WiderPermissions.Changes(GrantedPermissions.From(Load(from, agentFrom)), Load(to, agentTo));

    [Theory]
    [InlineData("""{}""", """{ "lead": true }""", "delegation: lead off -> on")]
    [InlineData("""{}""", """{ "autopilot": true }""",
        "delegation: autopilot off -> on (not a sandbox: what a build or a test runs is not checked)")]
    [InlineData("""{ "undoSeconds": 60 }""", """{ "undoSeconds": 59 }""", "delegation: undo window 60 s -> 59 s")]
    [InlineData("""{ "commands": ["make"] }""", """{ "commands": ["npm test", "make"] }""", "delegation: autopilot command + npm test")]
    [InlineData("""{}""", """{ "escalate": ["push", "delete-outside", "network"] }""", "delegation: no longer always for the human: secrets")]
    [InlineData("""{ "escalate": ["db"], "categories": { "db": ["psql", "sqlite3"] } }""",
        """{ "escalate": ["db"], "categories": { "db": ["psql"] } }""", "delegation: category db - sqlite3")]
    [InlineData("""{ "escalate": ["db"], "categories": { "db": ["psql"] } }""",
        """{ "escalate": ["db"], "categories": { "db": ["psql -l"] } }""", "delegation: category db - psql")]
    public void More_freedom_is_shown_to_the_human(string from, string to, string line) => Assert.Equal([line], Changes(from, to));

    [Fact]
    public void A_category_an_agent_no_longer_adds_is_wider() =>
        Assert.Equal(["delegation: no longer always for the human: deploy"], Changes(Base, Base, """{ "escalateAlso": ["deploy"] }""", "{}"));

    [Fact]
    public void Settings_that_only_narrow_need_no_confirmation()
    {
        Assert.Empty(Changes(Base, Base));
        Assert.Empty(Changes(Base, """
            { "lead": false, "undoSeconds": 61, "commands": [], "escalate": ["db", "network", "push", "secrets"],
              "categories": { "db": ["mysql", "sqlite3", "psql"] } }
            """));
    }

    [Fact]
    public void Changes_made_while_the_routes_are_off_are_shown_too()
    {
        // Otherwise the later "lead off -> on" would hide them.
        Assert.Equal(["delegation: undo window 30 s -> 10 s"], Changes("{}", """{ "undoSeconds": 10 }"""));
    }

    [Fact]
    public void A_first_start_shows_everything_beyond_the_defaults()
    {
        var agent = Load("""{ "lead": true, "undoSeconds": 10, "escalate": ["push", "delete-outside", "secrets"] }""");

        Assert.Equal(
            ["first start: delegation: lead off -> on", "first start: delegation: undo window 30 s -> 10 s",
             "first start: delegation: no longer always for the human: network"],
            WiderPermissions.ForStart(null, Project, agent));
        Assert.Empty(WiderPermissions.ForStart(null, Project, Load("{}")));
    }

    [Fact]
    public void A_state_without_recorded_permissions_shows_the_delegation_as_well()
    {
        var state = new RunnerState
        {
            Agent = "a", ProjectId = "01P", Cli = "claude", Pid = 1, State = RunnerStatus.Stopped, Since = DateTimeOffset.UtcNow, SessionId = "s",
        };

        Assert.Equal([WiderPermissions.NotRecorded, "delegation: lead off -> on"],
            WiderPermissions.ForStart(state, Project, Load("""{ "lead": true }""")));
    }

    [Theory]
    [InlineData("""{ "lead": true }""")]
    [InlineData("""{ "autopilot": true }""")]
    [InlineData("""{ "leadTimeoutMinutes": 6 }""")]
    [InlineData("""{ "undoSeconds": 31 }""")]
    [InlineData("""{ "commands": ["make"] }""")]
    [InlineData("""{ "escalate": ["push"] }""")]
    [InlineData("""{ "categories": { "db": ["psql"] } }""")]
    public void An_approval_is_bound_to_every_setting(string settings) =>
        Assert.NotEqual(WiderPermissions.Fingerprint(Load(), []), WiderPermissions.Fingerprint(Load(settings), []));
}
