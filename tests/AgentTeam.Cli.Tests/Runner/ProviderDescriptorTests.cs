using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests.Runner;

public sealed class ProviderDescriptorTests
{
    [Theory]
    [InlineData("unknown")]
    [InlineData("Claude")]
    [InlineData("human")]
    public void Unregistered_names_have_no_adapter_and_join_as_other(string id)
    {
        Assert.Null(Adapters.Find(id));
        Assert.Equal(CliKind.Other, RunnerCommands.KindOf(id));
    }

    [Fact]
    public void Only_codex_uses_a_session_id_chosen_by_the_cli()
    {
        Assert.Equal("codex", Assert.Single(Adapters.All, adapter => adapter.SessionIdFromCli).Cli);
    }
}
