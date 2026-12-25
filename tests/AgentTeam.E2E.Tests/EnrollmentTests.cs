using AgentTeam.Cli;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

public sealed class EnrollmentTests
{
    [Theory]
    [InlineData("admin.token")]
    [InlineData("admin.origin")]
    public async Task Review004_repair_interrupted_bootstrap(string file)
    {
        await using var h = await E2EHarness.StartAsync();
        await h.StopServerAsync();
        File.Delete(Path.Combine(h.DataDir,file));
        await h.StartServerAsync();
        Assert.True(File.Exists(Path.Combine(h.DataDir,file)));
        Assert.Equal(0,(await h.TeamAsync(h.Root,"--server",h.ServerUrl,"projects")).ExitCode);
    }

    [Fact]
    public async Task Owner_bootstraps_privately_and_agent_can_resume_from_another_worktree()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("admission");
        var admin = Path.Combine(h.DataDir, "admin.token");
        Assert.True(File.Exists(admin));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(admin));
        var id = await h.InitProjectAsync(dir, "admission");
        Assert.NotEqual(0, (await h.TeamAsync(dir, "join", "alice", "--role", "dev")).ExitCode);
        var invite = (await h.TeamAsync(dir, "invite", "alice", "--role", "dev", "--json")).Json<InvitationDto>();
        var env = h.Env(dir) with { In = new StringReader(invite.Invitation) };
        Assert.Equal(0, await CliApp.RunAsync(["join","alice","--role","dev","--invite-stdin"], env));
        await h.StopServerAsync();
        await h.StartServerAsync();
        var resumed = await h.TeamAsync(h.NewProjectDir("other"), "--server", h.ServerUrl, "--project", id, "--as", "alice", "members");
        Assert.True(resumed.ExitCode == 0, resumed.Error);
    }
}
