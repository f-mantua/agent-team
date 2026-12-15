using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Domain;

public class NamesTests
{
    private static string CodeOf(Action action) => Assert.Throws<TeamException>(action).Code;

    [Theory]
    [InlineData("shop")]
    [InlineData("shop-backend")]
    [InlineData("a1")]
    public void Valid_project_names(string name) => Names.ValidateProject(name);

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("Shop")]
    [InlineData("-shop")]
    [InlineData("shop_backend")]
    public void Invalid_project_names(string name) =>
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateProject(name)));

    [Fact]
    public void Project_name_longer_than_63_chars_is_invalid() =>
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateProject(new string('a', 64))));

    [Theory]
    [InlineData("all")]
    [InlineData("human")]
    [InlineData("lead")]
    public void Reserved_names_cannot_be_teams_or_agents(string name)
    {
        Assert.Equal(ErrorCodes.ReservedName, CodeOf(() => Names.ValidateTeam(name)));
        Assert.Equal(ErrorCodes.ReservedName, CodeOf(() => Names.ValidateAgent(name)));
    }

    [Theory]
    [InlineData("x")]
    [InlineData("dev-1")]
    [InlineData("tester")]
    public void Valid_agent_names(string name) => Names.ValidateAgent(name);

    [Theory]
    [InlineData("Dev")]
    [InlineData("dev 1")]
    [InlineData("dev@team")]
    public void Invalid_agent_names(string name) =>
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateAgent(name)));

    [Theory]
    [InlineData("lead")]
    [InlineData("dev")]
    [InlineData("tester")]
    [InlineData("reviewer")]
    [InlineData("data-engineer")]
    public void Valid_roles(string role) => Names.ValidateRole(role);

    [Theory]
    [InlineData("human")]
    [InlineData("Dev")]
    [InlineData("1dev")]
    public void Invalid_roles_for_agents(string role) =>
        Assert.NotNull(Assert.Throws<TeamException>(() => Names.ValidateRole(role)));

    [Theory]
    [InlineData("login")]
    [InlineData("feat.login_v2-final")]
    public void Valid_threads(string thread) => Names.ValidateThread(thread);

    [Theory]
    [InlineData("")]
    [InlineData("with spaces")]
    [InlineData("a/b")]
    public void Invalid_threads(string thread) =>
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateThread(thread)));

    /// <summary>LF, CR LF, NUL, LINE SEPARATOR.</summary>
    public static TheoryData<string> Tails => ["\n", "\r\n", "\0", ((char)0x2028).ToString()];

    [Theory]
    [MemberData(nameof(Tails))]
    public void Names_match_as_a_whole_so_a_trailing_line_break_or_control_character_is_invalid(string tail)
    {
        // T-18 (protocol §2): in .NET `$` also matches before a final "\n".
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateProject("shop" + tail)));
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateTeam("front" + tail)));
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateAgent("dev-1" + tail)));
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateRole("data-engineer" + tail)));
        Assert.Equal(ErrorCodes.ValidationError, CodeOf(() => Names.ValidateThread("login" + tail)));
        Assert.False(Names.IsValidAgentSegment("dev-1" + tail));
        Assert.False(Names.IsValidTeamSegment("front" + tail));
    }
}
