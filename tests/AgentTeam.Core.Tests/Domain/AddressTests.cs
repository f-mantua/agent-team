using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Domain;

public class AddressTests
{
    [Fact]
    public void Plain_name_is_an_agent() =>
        Assert.Equal(new Address(AddressKind.Agent, "tester", null), Address.Parse("tester"));

    [Fact]
    public void Name_at_team_is_a_qualified_agent() =>
        Assert.Equal(new Address(AddressKind.Agent, "tester", "backend"), Address.Parse("tester@backend"));

    [Fact]
    public void At_team_is_a_team_broadcast() =>
        Assert.Equal(new Address(AddressKind.Team, null, "frontend"), Address.Parse("@frontend"));

    [Fact]
    public void Lead_at_team_is_the_team_lead() =>
        Assert.Equal(new Address(AddressKind.TeamLead, null, "frontend"), Address.Parse("lead@frontend"));

    [Fact]
    public void Human_is_the_human() =>
        Assert.Equal(AddressKind.Human, Address.Parse("human").Kind);

    [Fact]
    public void At_all_is_project_broadcast() =>
        Assert.Equal(AddressKind.All, Address.Parse("@all").Kind);

    [Fact]
    public void Addresses_are_trimmed_and_lowercased() =>
        Assert.Equal(new Address(AddressKind.Agent, "dev-1", "backend"), Address.Parse("  Dev-1@Backend "));

    [Theory]
    [InlineData("")]
    [InlineData("@")]
    [InlineData("a@b@c")]
    [InlineData("dev 1")]
    [InlineData("lead")]
    [InlineData("all")]
    [InlineData("tester@")]
    public void Malformed_addresses_are_rejected(string raw) =>
        Assert.Equal(ErrorCodes.ValidationError, Assert.Throws<TeamException>(() => Address.Parse(raw)).Code);

    [Fact]
    public void Try_parse_reads_a_sender_without_throwing()
    {
        // T-17 step 3 (maint 2/7 d): the runner reads a message's From with the parser, not Split('@').
        Assert.True(Address.TryParse("dev-1@default", out var agent));
        Assert.Equal(new Address(AddressKind.Agent, "dev-1", "default"), agent);
        Assert.True(Address.TryParse("human", out var human));
        Assert.Equal(AddressKind.Human, human!.Kind);
        Assert.True(Address.TryParse("human@default", out var humanInTeam));
        Assert.Equal(AddressKind.Human, humanInTeam!.Kind);

        Assert.False(Address.TryParse("a@b@c", out var bad));
        Assert.Null(bad);
        Assert.False(Address.TryParse(null, out _));
    }

    [Fact]
    public void Broadcast_kinds_are_flagged()
    {
        Assert.True(Address.Parse("@all").IsBroadcast);
        Assert.True(Address.Parse("@frontend").IsBroadcast);
        Assert.False(Address.Parse("lead@frontend").IsBroadcast);
        Assert.False(Address.Parse("tester").IsBroadcast);
    }

    [Fact]
    public void ToString_gives_canonical_form()
    {
        Assert.Equal("tester@backend", Address.Parse("tester@backend").ToString());
        Assert.Equal("@all", Address.Parse("@all").ToString());
        Assert.Equal("lead@frontend", Address.Parse("lead@frontend").ToString());
    }
}
