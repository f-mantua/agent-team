using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Domain;

/// <summary>Which addresses a pull request may have (specs/011-task-pull-requests/data-model.md "Address rules").</summary>
public class PullRequestAddressTests
{
    [Theory]
    [InlineData("https://github.com/f-mantua/agent-team/pull/51")]
    [InlineData("https://github.com/F-Mantua/Agent-Team/pull/51")]
    [InlineData("HTTPS://GitHub.com/f-mantua/agent-team/pull/51")]
    [InlineData("https://github.com:443/f-mantua/agent-team/pull/51")]
    [InlineData("https://github.com/f-mantua/agent-team/pull/51/")]
    [InlineData("https://github.com/f-mantua/agent-team/pull/51/files")]
    [InlineData("https://github.com/f-mantua/agent-team/pull/51?diff=split&w=1")]
    [InlineData("https://github.com/f-mantua/agent-team/pull/51#issuecomment-7")]
    public void Every_form_of_a_GitHub_pull_request_is_the_same_address(string text)
    {
        var address = PullRequestAddress.Parse(text);

        Assert.Equal("https://github.com/f-mantua/agent-team/pull/51", address.Url);
        Assert.Equal("f-mantua/agent-team", address.Repository);
        Assert.Equal(51, address.Number);
    }

    [Fact]
    public void A_GitHub_repository_name_may_have_dots_and_underscores()
    {
        Assert.Equal("some-org/my_site.github.io", PullRequestAddress.Parse("https://github.com/some-org/my_site.github.io/pull/3").Repository);
    }

    [Theory]
    [InlineData("https://git.example.org/Team/App/-/merge_requests/7?tab=Diffs", "https://git.example.org/Team/App/-/merge_requests/7?tab=Diffs")]
    [InlineData("https://git.example.org/Team/App/pulls/7#note-2", "https://git.example.org/Team/App/pulls/7")]
    [InlineData("https://github.com.example.org/a/b/pull/1", "https://github.com.example.org/a/b/pull/1")]
    public void Another_host_is_kept_as_written_without_the_fragment(string text, string url)
    {
        var address = PullRequestAddress.Parse(text);

        Assert.Equal(url, address.Url);
        Assert.Null(address.Repository);
        Assert.Null(address.Number);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("T-88")]
    [InlineData("github.com/o/r/pull/1")]
    [InlineData("http://github.com/o/r/pull/1")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("https://")]
    [InlineData("https://someone@github.com/o/r/pull/1")]
    [InlineData("https://someone:word@git.example.org/o/r/pull/1")]
    [InlineData("https://git.example.org/a b")]
    [InlineData(" https://github.com/o/r/pull/1")]
    [InlineData("https://git.example.org/a\nb")]
    [InlineData("https://git.example.org/a\u001b[31m")]
    [InlineData("https://git.example.org/a\u2028b")]
    [InlineData("https://git.example.org/a\"b")]
    [InlineData("https://git.example.org/a'b")]
    [InlineData("https://git.example.org/<b>")]
    public void An_address_that_is_not_a_plain_https_one_is_refused(string? text) => AssertRefused(text);

    [Theory]
    [InlineData("https://github.com/")]
    [InlineData("https://github.com/o/r")]
    [InlineData("https://github.com/o/r/issues/1")]
    [InlineData("https://github.com/o/r/pull/")]
    [InlineData("https://github.com/o/r/pull/new")]
    [InlineData("https://github.com/o/r/pull/0")]
    [InlineData("https://github.com/o/r/pull/-1")]
    [InlineData("https://github.com/o/r/pull/99999999999999")]
    [InlineData("https://github.com/o/../pull/1")]
    [InlineData("https://github.com/o/%2e%2e/pull/1")]
    [InlineData("https://github.com/o/r%2Fx/pull/1")]
    [InlineData("https://github.com/o/r\u00e9/pull/1")]
    public void A_GitHub_address_that_is_not_a_pull_request_is_refused(string text) => AssertRefused(text);

    [Fact]
    public void The_longest_address_has_500_characters()
    {
        const string start = "https://git.example.org/";
        var longest = start + new string('a', 500 - start.Length);

        Assert.Equal(longest, PullRequestAddress.Parse(longest).Url);
        AssertRefused(longest + "a");
    }

    [Fact]
    public void The_refusal_does_not_repeat_a_password()
    {
        Assert.DoesNotContain("kiwi", AssertRefused("https://someone:kiwi@github.com/o/r/pull/1").Message, StringComparison.Ordinal);
    }

    private static TeamException AssertRefused(string? text)
    {
        var error = Assert.Throws<TeamException>(() => PullRequestAddress.Parse(text));
        Assert.Equal(ErrorCodes.ValidationError, error.Code);
        Assert.Equal("url", error.Details!["field"]!.ToString());
        return error;
    }
}
