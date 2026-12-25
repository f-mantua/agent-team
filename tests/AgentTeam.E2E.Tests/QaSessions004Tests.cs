using System.Net;
using AgentTeam.Cli;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>QA acceptance probe for specs/004 US3/US4 (T-36): the session commands of the CLI on the real stack.</summary>
public sealed class QaSessions004Tests
{
    [Fact]
    public async Task Renew_revoke_and_recover_one_agent_from_the_cli_without_touching_another()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("sessions");
        var id = await h.InitProjectAsync(dir, "sessions", ("alice", "dev"), ("bob", "dev"));
        var original = h.Token(id, "alice");

        var renewed = await h.TeamAsync(dir, "--as", "alice", "renew");
        Assert.True(renewed.ExitCode == 0, renewed.Error);
        var current = h.Token(id, "alice");
        Assert.NotEqual(original, current);
        Assert.DoesNotContain(current, renewed.Out);
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "alice", "members")).ExitCode);

        var listed = await h.TeamAsync(dir, "sessions", "--json");
        Assert.DoesNotContain(current, listed.Out);
        var session = Assert.Single(listed.Json<SessionDto[]>(), s => s.Agent == "alice");
        Assert.NotEqual(0, (await h.TeamAsync(dir, "--as", "alice", "sessions")).ExitCode);
        Assert.NotEqual(0, (await h.TeamAsync(dir, "invite", "alice", "--role", "dev")).ExitCode); // still active

        Assert.Equal(0, (await h.TeamAsync(dir, "revoke", session.Id)).ExitCode);
        Assert.Equal(0, (await h.TeamAsync(dir, "revoke", session.Id)).ExitCode); // idempotent
        foreach (var token in new[] { original, current })
        {
            using var http = h.Http(token);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(Routes.Fill(Routes.Me, ("projectId", id)))).StatusCode);
        }
        Assert.NotEqual(0, (await h.TeamAsync(dir, "--as", "alice", "members")).ExitCode);
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "bob", "members")).ExitCode);

        var invite = await h.TeamAsync(dir, "invite", "alice", "--role", "dev");
        Assert.True(invite.ExitCode == 0, invite.Error);
        var error = new StringWriter();
        var exit = await CliApp.RunAsync(["join", "alice", "--role", "dev", "--invite-stdin"],
            h.Env(dir) with { In = new StringReader(invite.Out), Error = error });
        Assert.True(exit == 0, error.ToString());
        Assert.Equal(0, (await h.TeamAsync(dir, "--as", "alice", "members")).ExitCode);
    }
}
