using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests;

/// <summary>Error codes added by 002 (specs/001-team-messaging/contracts/errors.md).</summary>
public class ErrorCatalogTests
{
    [Fact]
    public void Human_only_maps_to_403_and_exit_code_3()
    {
        Assert.Equal("human_only", ErrorCodes.HumanOnly);
        Assert.Contains(ErrorCodes.HumanOnly, ErrorCatalog.KnownCodes);
        Assert.Equal(403, ErrorCatalog.HttpStatus(ErrorCodes.HumanOnly));
        Assert.Equal(3, ErrorCatalog.ExitCode(ErrorCodes.HumanOnly));
    }
}
