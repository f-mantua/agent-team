using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

public class AgentsFileTests
{
    private const string Example = """
        {
          "version": 1,
          "defaults": {
            "permissions": "ask",
            "maxTurnsPerHour": 20,
            "permissionTimeoutMinutes": 15,
            "turnTimeoutMinutes": 60
          },
          "agents": [
            { "name": "architect", "role": "lead",   "cli": "claude", "model": "opus" },
            { "name": "be-dev",    "role": "dev",    "cli": "claude", "workdir": "../agent-team-be" },
            { "name": "fe-dev",    "role": "dev",    "cli": "copilot", "workdir": "../agent-team-fe",
              "allow": ["shell(dotnet build:*)", "shell(dotnet test:*)"] },
            { "name": "tester",    "role": "tester", "cli": "claude", "workdir": "../agent-team-test",
              "permissions": "edits", "allow": ["Bash(./scripts/check.sh:*)"] }
          ]
        }
        """;

    [Fact]
    public void The_contract_example_loads_with_defaults_applied()
    {
        using var dirs = new TempDirs();
        var be = dirs.NewDir("agent-team-be");
        var fe = dirs.NewDir("agent-team-fe");
        var test = dirs.NewDir("agent-team-test");
        Write(dirs, Example);

        var agents = AgentsFile.Load(dirs.Project);

        Assert.Equal(["architect", "be-dev", "fe-dev", "tester"], agents.Select(a => a.Name));
        var architect = agents[0];
        Assert.Equal("lead", architect.Role);
        Assert.Equal("default", architect.Team);
        Assert.Equal("claude", architect.Cli);
        Assert.Equal("opus", architect.Model);
        Assert.Equal(dirs.Project, architect.Workdir);
        Assert.Equal(PermissionProfile.Ask, architect.Permissions);
        Assert.Empty(architect.Allow);
        Assert.Empty(architect.Deny);
        Assert.False(architect.AcceptRisk);
        Assert.Equal(20, architect.MaxTurnsPerHour);
        Assert.Equal(15, architect.PermissionTimeoutMinutes);
        Assert.Equal(60, architect.TurnTimeoutMinutes);
        Assert.Null(agents[1].Model);
        Assert.Equal(be, agents[1].Workdir);
        Assert.Equal("copilot", agents[2].Cli);
        Assert.Equal(fe, agents[2].Workdir);
        Assert.Equal(["shell(dotnet build:*)", "shell(dotnet test:*)"], agents[2].Allow);
        Assert.Equal(test, agents[3].Workdir);
        Assert.Equal(PermissionProfile.Edits, agents[3].Permissions);
        Assert.Equal(["Bash(./scripts/check.sh:*)"], agents[3].Allow);
    }

    [Fact]
    public void Defaults_come_from_the_file_then_from_the_contract_and_agents_override_them()
    {
        using var dirs = new TempDirs();
        Write(dirs, """
            {
              "version": 1,
              "defaults": { "permissions": "readonly", "maxTurnsPerHour": 5 },
              "agents": [
                { "name": "a", "role": "dev", "cli": "claude" },
                { "name": "b", "role": "reviewer", "cli": "copilot", "team": "web", "permissions": "trusted", "acceptRisk": true,
                  "maxTurnsPerHour": 600, "permissionTimeoutMinutes": 120, "turnTimeoutMinutes": 720,
                  "allow": [], "deny": ["Bash(rm:*)"] }
              ]
            }
            """);

        var agents = AgentsFile.Load(dirs.Project);

        Assert.Equal(PermissionProfile.ReadOnly, agents[0].Permissions);
        Assert.Equal(5, agents[0].MaxTurnsPerHour);
        Assert.Equal(15, agents[0].PermissionTimeoutMinutes);
        Assert.Equal(60, agents[0].TurnTimeoutMinutes);
        Assert.Equal("web", agents[1].Team);
        Assert.Equal(PermissionProfile.Trusted, agents[1].Permissions);
        Assert.True(agents[1].AcceptRisk);
        Assert.Equal(600, agents[1].MaxTurnsPerHour);
        Assert.Equal(120, agents[1].PermissionTimeoutMinutes);
        Assert.Equal(720, agents[1].TurnTimeoutMinutes);
        Assert.Equal(["Bash(rm:*)"], agents[1].Deny);
    }

    [Fact]
    public void Without_defaults_the_contract_defaults_apply()
    {
        using var dirs = new TempDirs();
        Write(dirs, """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "workdir": "." } ] }""");

        var agent = Assert.Single(AgentsFile.Load(dirs.Project));

        Assert.Equal(PermissionProfile.Ask, agent.Permissions);
        Assert.Equal(20, agent.MaxTurnsPerHour);
        Assert.Equal(15, agent.PermissionTimeoutMinutes);
        Assert.Equal(60, agent.TurnTimeoutMinutes);
        Assert.Equal(dirs.Project, agent.Workdir);
    }

    [Fact]
    public void A_codex_agent_may_set_model_and_reasoning_effort()
    {
        using var dirs = new TempDirs();
        Write(dirs, """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "codex", "model": "gpt-5.5", "reasoningEffort": "high" } ] }""");

        var agent = Assert.Single(AgentsFile.Load(dirs.Project));

        Assert.Equal("codex", agent.Cli);
        Assert.Equal("gpt-5.5", agent.Model);
        Assert.Equal("high", agent.ReasoningEffort);
    }

    [Fact]
    public void Reasoning_effort_is_unset_by_default()
    {
        using var dirs = new TempDirs();
        Write(dirs, """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "codex" } ] }""");

        Assert.Null(Assert.Single(AgentsFile.Load(dirs.Project)).ReasoningEffort);
    }

    [Fact]
    public void An_absolute_workdir_is_kept()
    {
        using var dirs = new TempDirs();
        var elsewhere = dirs.NewDir("elsewhere");
        Write(dirs, $$"""{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "workdir": {{System.Text.Json.JsonSerializer.Serialize(elsewhere)}} } ] }""");

        Assert.Equal(elsewhere, Assert.Single(AgentsFile.Load(dirs.Project)).Workdir);
    }

    [Fact]
    public void A_workdir_is_the_folder_the_cli_really_works_in_links_resolved_before_dot_dot()
    {
        // PR #14 item 7 (tester's E2E): 'out/..' with out -> <elsewhere>/sub is <elsewhere> for the OS, not the project.
        using var dirs = new TempDirs();
        var elsewhere = dirs.NewDir("elsewhere");
        var sub = Directory.CreateDirectory(Path.Combine(elsewhere, "sub")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(dirs.Project, "out"), sub);
        Write(dirs, """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "workdir": "out/.." } ] }""");

        Assert.Equal(elsewhere, Assert.Single(AgentsFile.Load(dirs.Project)).Workdir);
    }

    public static TheoryData<string, string> Invalid => new()
    {
        // FR-002: version, CLI, profile, name, reserved name, role, trusted without acceptRisk, workdir
        { """{ "version": 2, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "version" },
        { """{ "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "version" },
        { """{ "version": "1", "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "version" },
        { """{ "version": 1 }""", "agents" },
        { """{ "version": 1, "agents": [] }""", "agents" },
        { """{ "version": 1, "agents": {} }""", "agents" },
        { """{ "version": 1, "agents": [ 5 ] }""", "agents[0]" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude" }, { "name": "b", "role": "dev", "cli": "gemini" } ] }""", "agents[1].cli" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "reasoningEffort": "high" } ] }""", "agents[0].reasoningEffort" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "copilot", "reasoningEffort": "low" } ] }""", "agents[0].reasoningEffort" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "codex", "reasoningEffort": "" } ] }""", "agents[0].reasoningEffort" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "codex", "reasoningEffort": "Very High!" } ] }""", "agents[0].reasoningEffort" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "codex", "reasoningEffort": 3 } ] }""", "agents[0].reasoningEffort" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev" } ] }""", "agents[0].cli" },
        { """{ "version": 1, "defaults": { "permissions": "yolo" }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.permissions" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "permissions": "all" } ] }""", "agents[0].permissions" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude" }, { "name": "a", "role": "dev", "cli": "claude" } ] }""", "agents[1].name" },
        { """{ "version": 1, "agents": [ { "role": "dev", "cli": "claude" } ] }""", "agents[0].name" },
        { """{ "version": 1, "agents": [ { "name": "Be Dev", "role": "dev", "cli": "claude" } ] }""", "agents[0].name" },
        { """{ "version": 1, "agents": [ { "name": "human", "role": "dev", "cli": "claude" } ] }""", "agents[0].name" },
        { """{ "version": 1, "agents": [ { "name": "all", "role": "dev", "cli": "claude" } ] }""", "agents[0].name" },
        { """{ "version": 1, "agents": [ { "name": "lead", "role": "dev", "cli": "claude" } ] }""", "agents[0].name" },
        { """{ "version": 1, "agents": [ { "name": "a", "cli": "claude" } ] }""", "agents[0].role" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "Dev!", "cli": "claude" } ] }""", "agents[0].role" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "human", "cli": "claude" } ] }""", "agents[0].role" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "team": "Web Team" } ] }""", "agents[0].team" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "model": "" } ] }""", "agents[0].model" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "permissions": "trusted" } ] }""", "agents[0].acceptRisk" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "permissions": "trusted", "acceptRisk": false } ] }""", "agents[0].acceptRisk" },
        { """{ "version": 1, "defaults": { "permissions": "trusted" }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "agents[0].acceptRisk" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "acceptRisk": "yes" } ] }""", "agents[0].acceptRisk" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "workdir": "missing" } ] }""", "agents[0].workdir" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "workdir": "" } ] }""", "agents[0].workdir" },
        { """{ "version": 1, "defaults": { "maxTurnsPerHour": 0 }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.maxTurnsPerHour" },
        { """{ "version": 1, "defaults": { "maxTurnsPerHour": 601 }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.maxTurnsPerHour" },
        { """{ "version": 1, "defaults": { "permissionTimeoutMinutes": 121 }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.permissionTimeoutMinutes" },
        { """{ "version": 1, "defaults": { "turnTimeoutMinutes": 721 }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.turnTimeoutMinutes" },
        { """{ "version": 1, "defaults": { "turnTimeoutMinutes": 1.5 }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.turnTimeoutMinutes" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "maxTurnsPerHour": 0 } ] }""", "agents[0].maxTurnsPerHour" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "permissionTimeoutMinutes": 0 } ] }""", "agents[0].permissionTimeoutMinutes" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "turnTimeoutMinutes": "60" } ] }""", "agents[0].turnTimeoutMinutes" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "allow": "Bash" } ] }""", "agents[0].allow" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "deny": [ "ok", 3 ] } ] }""", "agents[0].deny[1]" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "allow": [ "" ] } ] }""", "agents[0].allow[0]" },
        { """{ "version": 1, "defaults": [], "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults" },
        // unknown properties: a typo must not be silent
        { """{ "version": 1, "agnets": [], "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "agnets" },
        { """{ "version": 1, "defaults": { "maxTurns": 3 }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.maxTurns" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude", "modle": "opus" } ] }""", "agents[0].modle" },
        { """{ "version": 1, "defaults": { "acceptRisk": true }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.acceptRisk" },
        // a repeated property must not be silently resolved either way
        { """{ "version": 1, "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "version" },
        { """{ "version": 1, "defaults": { "permissions": "ask", "permissions": "edits" }, "agents": [ { "name": "a", "role": "dev", "cli": "claude" } ] }""", "defaults.permissions" },
        { """{ "version": 1, "agents": [ { "name": "a", "role": "dev", "cli": "claude" }, { "name": "b", "role": "dev", "cli": "claude", "permissions": "readonly", "permissions": "trusted", "acceptRisk": true } ] }""", "agents[1].permissions" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_files_are_rejected_naming_the_field_and_the_file(string json, string field)
    {
        using var dirs = new TempDirs();
        Write(dirs, json);

        var ex = Assert.Throws<CliException>(() => AgentsFile.Load(dirs.Project));

        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Equal(2, ex.ExitCode);
        Assert.Equal(field, (string?)ex.Details?["field"]);
        Assert.Contains(AgentsFile.PathIn(dirs.Project), ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"version\": 1, ")]
    [InlineData("[]")]
    [InlineData("null")]
    public void A_file_that_is_not_a_json_object_is_rejected(string json)
    {
        using var dirs = new TempDirs();
        Write(dirs, json);

        var ex = Assert.Throws<CliException>(() => AgentsFile.Load(dirs.Project));

        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Contains(AgentsFile.PathIn(dirs.Project), ex.Message);
    }

    [Fact]
    public void A_missing_file_is_a_validation_error_with_an_example_to_start_from()
    {
        using var dirs = new TempDirs();

        var ex = Assert.Throws<CliException>(() => AgentsFile.Load(dirs.Project));

        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Contains(AgentsFile.PathIn(dirs.Project), ex.Message);
        Assert.Contains("\"version\": 1", ex.Message);
        Assert.Contains("\"agents\"", ex.Message);
        Assert.Equal(AgentsFile.PathIn(dirs.Project), (string?)ex.Details?["file"]);
    }

    [Fact]
    public void The_example_in_the_hint_is_itself_a_valid_file()
    {
        using var dirs = new TempDirs();
        Write(dirs, AgentsFile.Example);

        Assert.NotEmpty(AgentsFile.Load(dirs.Project));
    }

    private static void Write(TempDirs dirs, string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AgentsFile.PathIn(dirs.Project))!);
        File.WriteAllText(AgentsFile.PathIn(dirs.Project), json);
    }
}
