using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>The `team` executable that runners, hooks and MCP configs start: never the dotnet host of a `dotnet run` build.</summary>
public sealed class TeamExecutableTests : IDisposable
{
    readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    [Theory]
    [InlineData("/opt/team/team")]
    [InlineData(@"C:\tools\team.exe")]
    [InlineData("/home/me/.dotnet/tools/team")]
    public void An_installed_team_is_used_as_is(string path)
    {
        Assert.Equal(path, TeamExecutable.Require(Cli.Offline(dirs) with { TeamExecutable = path }));
    }

    [Theory]
    [InlineData("/usr/share/dotnet/dotnet")]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe")]
    [InlineData("/usr/lib/dotnet/DOTNET.EXE")]
    public void The_dotnet_host_is_refused(string path)
    {
        var ex = Assert.Throws<CliException>(() => TeamExecutable.Require(Cli.Offline(dirs) with { TeamExecutable = path }));

        Assert.Equal(ErrorCodes.ValidationError, ex.Code);
        Assert.Contains("not dotnet run", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_default_is_the_running_process()
    {
        Assert.Equal(Environment.ProcessPath, new CliEnvironment().TeamExecutable);
        Assert.Equal(TimeSpan.FromSeconds(10), new CliEnvironment().StopWait);
    }
}
