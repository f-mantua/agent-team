using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Domain;

/// <summary>One parser for enum values given as text by REST and MCP callers (security review D1).</summary>
public class EnumTextTests
{
    [Theory]
    [InlineData("doing", TaskState.Doing)]
    [InlineData(" Review ", TaskState.Review)]
    [InlineData("BLOCKED", TaskState.Blocked)]
    public void Names_are_parsed_ignoring_case_and_spaces(string text, TaskState expected) =>
        Assert.Equal(expected, EnumText.ParseOrNull<TaskState>(text, "status"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Empty_is_null(string? text) => Assert.Null(EnumText.ParseOrNull<TaskState>(text, "status"));

    [Theory]
    [InlineData("1")]
    [InlineData("99")]
    [InlineData("-1")]
    [InlineData("finished")]
    [InlineData("doing,done")]
    public void Numbers_combinations_and_unknown_names_are_validation_errors_listing_the_values(string text)
    {
        var error = Assert.Throws<TeamException>(() => EnumText.ParseOrNull<TaskState>(text, "status"));

        Assert.Equal(ErrorCodes.ValidationError, error.Code);
        Assert.Contains("todo, doing, review, done, blocked", error.Message);
        Assert.Equal("status", error.Details?["field"]?.ToString());
    }
}
