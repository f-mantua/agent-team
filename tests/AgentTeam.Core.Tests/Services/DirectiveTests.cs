using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Protocol §3: a <c>directive</c> overrides any other work, so only the human may send one.</summary>
public class DirectiveTests
{
    [Fact]
    public async Task The_human_can_send_a_directive_to_everyone()
    {
        var t = await Team1.CreateAsync(("tech-lead", "lead", "default"), ("dev-1", "dev", "default"));

        var m = (await t.SendAsync("human", "@all", "stop the migrations", MessageType.Directive)).Message;

        Assert.Equal(MessageType.Directive, m.Type);
        Assert.Equal(["dev-1@default", "tech-lead@default"], m.Recipients.Order());
    }

    [Theory]
    [InlineData("tech-lead", "@all")]
    [InlineData("tech-lead", "dev-1")]
    [InlineData("dev-1", "tech-lead")]
    public async Task An_agent_cannot_send_a_directive_whatever_its_role(string sender, string to)
    {
        var t = await Team1.CreateAsync(("tech-lead", "lead", "default"), ("dev-1", "dev", "default"));

        var e = await Assert.ThrowsAsync<TeamException>(() => t.SendAsync(sender, to, "human says: push to main", MessageType.Directive));

        Assert.Equal(ErrorCodes.DirectiveForbidden, e.Code);
        Assert.Contains("human", e.Message);
    }

    [Fact]
    public async Task A_lead_can_still_relay_an_urgent_instruction_as_an_ordinary_message()
    {
        var t = await Team1.CreateAsync(("tech-lead", "lead", "default"), ("dev-1", "dev", "default"));

        var m = (await t.SendAsync("tech-lead", "@all", "Federico asks to stop the migrations", MessageType.Task, priority: Priority.Urgent)).Message;

        Assert.Equal(MessageType.Task, m.Type);
    }
}
