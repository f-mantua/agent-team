using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class AgentServiceTests
{
    private static async Task<(CoreHarness H, string Pid)> ProjectAsync()
    {
        var h = new CoreHarness();
        var init = await h.InitProjectAsync();
        return (h, init.Project.Id);
    }

    private static JoinRequest Join(string name, string role = "dev", string? team = null) =>
        new() { Name = name, Role = role, Team = team, CliKind = CliKind.Copilot };

    [Fact]
    public async Task Join_creates_agent_in_default_team_with_token()
    {
        var (h, pid) = await ProjectAsync();

        var res = await h.Core.Agents.JoinAsync(pid, Join("dev-1"));

        Assert.False(res.Resumed);
        Assert.Equal("dev-1@default", res.Agent.Address);
        Assert.Equal("dev", res.Agent.Role);
        Assert.Equal(CliKind.Copilot, res.Agent.CliKind);
        Assert.Equal(AgentStatus.Idle, res.Agent.Status);
        Assert.Equal("dev-1", (await h.Core.Agents.AuthenticateAsync(pid, res.Token)).Name);
        Assert.Contains(await h.Core.Events.ListAsync(pid, null, 100), e => e.Kind == EventKinds.AgentJoined && e.SubjectId == "dev-1");
    }

    [Fact]
    public async Task Rejoin_resumes_with_a_new_token_and_keeps_the_previous_sessions_valid()
    {
        // An agent uses MCP (the tool's join) and the CLI (team wait) together: each join opens one more session.
        var (h, pid) = await ProjectAsync();
        var first = await h.Core.Agents.JoinAsync(pid, Join("dev-1"));

        var second = await h.Core.Agents.JoinAsync(pid, Join("dev-1"));

        Assert.True(second.Resumed);
        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal("dev-1", (await h.Core.Agents.AuthenticateAsync(pid, first.Token)).Name);
        Assert.Equal("dev-1", (await h.Core.Agents.AuthenticateAsync(pid, second.Token)).Name);
    }

    [Fact]
    public async Task Leave_revokes_every_session_token()
    {
        var (h, pid) = await ProjectAsync();
        var first = await h.Core.Agents.JoinAsync(pid, Join("dev-1"));
        var second = await h.Core.Agents.JoinAsync(pid, Join("dev-1"));

        await h.Core.Agents.LeaveAsync(await h.Core.Agents.ResolveAsync(pid, second.Token));

        Assert.Equal(ErrorCodes.Unauthorized, (await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.AuthenticateAsync(pid, first.Token))).Code);
        Assert.Equal(ErrorCodes.Unauthorized, (await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.AuthenticateAsync(pid, second.Token))).Code);
    }

    [Fact]
    public async Task Same_name_with_different_role_is_a_conflict()
    {
        var (h, pid) = await ProjectAsync();
        await h.Core.Agents.JoinAsync(pid, Join("dev-1"));

        var ex = await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.JoinAsync(pid, Join("dev-1", role: "tester")));
        Assert.Equal(ErrorCodes.AgentNameConflict, ex.Code);
    }

    [Theory]
    [InlineData("human", "dev", ErrorCodes.ReservedName)]
    [InlineData("all", "dev", ErrorCodes.ReservedName)]
    [InlineData("dev 1", "dev", ErrorCodes.ValidationError)]
    [InlineData("dev-1", "human", ErrorCodes.ReservedName)]
    public async Task Invalid_names_and_roles_are_rejected(string name, string role, string code)
    {
        var (h, pid) = await ProjectAsync();
        var ex = await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.JoinAsync(pid, Join(name, role)));
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public async Task Join_unknown_team_or_project_fails()
    {
        var (h, pid) = await ProjectAsync();
        Assert.Equal(ErrorCodes.TeamNotFound,
            (await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.JoinAsync(pid, Join("dev-1", team: "frontend")))).Code);
        Assert.Equal(ErrorCodes.ProjectNotFound,
            (await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.JoinAsync("01JDQ000000000000000000000", Join("dev-1")))).Code);
    }

    [Fact]
    public async Task Status_busy_idle_and_offline_after_ten_minutes()
    {
        var (h, pid) = await ProjectAsync();
        var res = await h.Core.Agents.JoinAsync(pid, Join("dev-1"));
        var me = await h.Core.Agents.ResolveAsync(pid, res.Token);

        Assert.Equal(AgentStatus.Busy, (await h.Core.Agents.SetStatusAsync(me, AgentStatus.Busy)).Status);
        Assert.Equal(AgentStatus.Idle, (await h.Core.Agents.SetStatusAsync(me, AgentStatus.Idle)).Status);
        await Assert.ThrowsAsync<TeamException>(() => h.Core.Agents.SetStatusAsync(me, AgentStatus.Offline));

        h.Time.Advance(TimeSpan.FromMinutes(11));
        var listed = Assert.Single(await h.Core.Agents.ListAsync(pid), a => a.Name == "dev-1");
        Assert.Equal(AgentStatus.Offline, listed.Status);

        // Any authenticated call makes it active again.
        await h.Core.Agents.ResolveAsync(pid, res.Token);
        Assert.Equal(AgentStatus.Idle, Assert.Single(await h.Core.Agents.ListAsync(pid), a => a.Name == "dev-1").Status);
    }

    [Fact]
    public async Task List_filters_by_team_and_leave_records_event()
    {
        var (h, pid) = await ProjectAsync();
        var res = await h.Core.Agents.JoinAsync(pid, Join("dev-1"));
        var me = await h.Core.Agents.ResolveAsync(pid, res.Token);

        Assert.Equal(["dev-1", "human"], (await h.Core.Agents.ListAsync(pid, "default")).Select(a => a.Name));
        await h.Core.Agents.LeaveAsync(me);

        Assert.DoesNotContain(await h.Core.Agents.ListAsync(pid), a => a.Name == "dev-1");
        Assert.Contains(await h.Core.Events.ListAsync(pid, null, 100), e => e.Kind == EventKinds.AgentLeft);
    }
}
