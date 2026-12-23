using AgentTeam.Core.Domain;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Mcp;
using Microsoft.Extensions.DependencyInjection;

namespace AgentTeam.Server.Tests;

public sealed class BindingTests
{
    [Fact]
    public async Task Stale_call_cannot_use_or_clear_a_new_binding()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var state = new McpSessionState(init.Project.Id);
        var core = app.App.Services.GetRequiredService<TeamCore>();
        state.Bind("expired");
        var stale = new McpCall(core, state);
        state.Bind(init.HumanToken);
        var failure = await Assert.ThrowsAsync<TeamException>(() => stale.RequireAgentAsync(default));
        Assert.Equal(ErrorCodes.NotJoined, failure.Code);
        Assert.True((await new McpCall(core, state).RequireAgentAsync(default)).IsHuman);
    }
}
