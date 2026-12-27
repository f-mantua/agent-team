using AgentTeam.Cli;

namespace AgentTeam.E2E.Tests;

/// <summary>QA probe for T-39 b: an offline reset and the pending invitations.</summary>
public sealed class QaResetInvites39Tests
{
    private static async Task<(int Exit, string Error)> JoinAsync(E2EHarness h, string dir, string name, string invite)
    {
        var error = new StringWriter();
        var exit = await CliApp.RunAsync(["join", name, "--role", "dev", "--invite-stdin"],
            h.Env(dir) with { In = new StringReader(invite), Out = new StringWriter(), Error = error });
        return (exit, error.ToString());
    }

    private static async Task<string> InviteAsync(E2EHarness h, string dir, string name)
    {
        var invite = await h.TeamAsync(dir, "invite", name, "--role", "dev");
        Assert.True(invite.ExitCode == 0, invite.Error);
        return invite.Out;
    }

    [Fact]
    public async Task Reset_kills_all_pending_invitations_of_this_project_only()
    {
        await using var h = await E2EHarness.StartAsync();
        var one = h.NewProjectDir("one");
        var two = h.NewProjectDir("two");
        await h.InitProjectAsync(one, "one", ("alice", "dev"));
        await h.InitProjectAsync(two, "two");
        var bob = await InviteAsync(h, one, "bob");
        var bobAgain = await InviteAsync(h, one, "bob");
        var carol = await InviteAsync(h, one, "carol");
        var dave = await InviteAsync(h, two, "dave");
        await h.StopServerAsync();
        var reset = await h.TeamAsync(one, "admin", "reset-human", "--data-dir", h.DataDir, "--server", h.ServerUrl);
        Assert.True(reset.ExitCode == 0, reset.Error);
        await h.StartServerAsync();

        foreach (var (name, invite) in new[] { ("bob", bob), ("bob", bobAgain), ("carol", carol) })
        {
            var refused = await JoinAsync(h, one, name, invite);
            Assert.NotEqual(0, refused.Exit);
            Assert.Contains("invitation", refused.Error, StringComparison.OrdinalIgnoreCase);
        }
        // Control: another project's invitation still works, so the refusals come from the reset.
        var other = await JoinAsync(h, two, "dave", dave);
        Assert.True(other.Exit == 0, other.Error);
        Assert.Equal(0, (await h.TeamAsync(one, "--as", "alice", "members")).ExitCode);
        var fresh = await JoinAsync(h, one, "bob", await InviteAsync(h, one, "bob"));
        Assert.True(fresh.Exit == 0, fresh.Error);
    }
}
