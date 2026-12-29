using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// T-80 (cases 2, 3 and 5 of the T-76 review): variables set without an assignment, options whose value is optional, and
/// variables after `time`. Only classified, nothing is run.
/// </summary>
public sealed class Review76VariablesTests : IDisposable
{
    readonly string _work = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("review76-").FullName);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    AgentSpec Agent() => new()
    {
        Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true },
    };

    Classification Classify(string command) =>
        Classifier.Classify(Agent(), PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _work));

    void AssertHuman(string category, string command)
    {
        var c = Classify(command);
        Assert.True(c.Route == ActionRoute.Human && c.Category == category && !c.IsKnownRead, $"{command}: {c}");
    }

    [Theory]
    [InlineData("printf '%n' PATH; ls")]
    [InlineData("printf -- '%n' PATH; ls")]
    [InlineData("printf 'abc%-5n' PATH")]
    [InlineData("printf '%*n' 3 PATH")]
    [InlineData("printf '%.2ln' PATH")]
    [InlineData("printf '%hhn' PATH")]
    [InlineData("printf '%%%n' PATH")]
    [InlineData("printf %s%n x PATH")]
    [InlineData("builtin printf '%n' PATH")]
    [InlineData("echo {PATH}>/dev/null; ls")]
    [InlineData("echo {PATH}>&1; ls")]
    [InlineData("echo {PATH}>>x")]
    [InlineData("exec {PATH}<x")]
    [InlineData("echo {PATH}<&0")]
    [InlineData("echo {PATH}>&-")]
    public void A_variable_set_without_an_assignment_is_unclear(string command) => AssertHuman("unclear", command);

    [Theory]
    [InlineData("printf '%s\\n' x")]
    [InlineData("printf '100%%n\\n'")]
    [InlineData("printf '%d new\\n' 3")]
    [InlineData("printf '%s' '%n'")]
    [InlineData("echo {PATH}")]
    [InlineData("git show HEAD@{1}")]
    public void What_sets_no_variable_is_still_a_known_read(string command) => Assert.True(Classify(command) is { Route: ActionRoute.Lead, IsKnownRead: true }, command);

    [Theory]
    [InlineData("od -An -c -w .env")]
    [InlineData("od -w .env")]
    [InlineData("od -w16 .env")]
    [InlineData("grep --context x .env")] // macOS: the number is optional
    [InlineData("jq -n '$ ENV'")]
    [InlineData("jq -n '$\nENV'")]
    public void Credentials_read_in_an_unusual_way_are_secrets(string command) => AssertHuman("secrets", command);

    [Theory]
    [InlineData("sed -l p .env")] // GNU: a number follows; macOS: nothing does, and .env is the file
    public void An_option_that_is_not_the_same_everywhere_is_for_the_human(string command) => Assert.Equal(ActionRoute.Human, Classify(command).Route);

    [Theory]
    [InlineData("time PATH=./src/bin ls")]
    [InlineData("time PATH=src ls")]
    [InlineData("time -p PATH=./src/bin ls")]
    [InlineData("time -- PATH=./src/bin ls")]
    [InlineData("time time PATH=./src/bin ls")]
    [InlineData("time CI=1 PATH=./src/bin ls")]
    [InlineData("time GIT_EXTERNAL_DIFF='git push origin main; true ./x' git diff")]
    [InlineData("time PATH=./src/bin")]
    [InlineData("time PATH+=:./src/bin ls")]
    [InlineData("time X=./a dropdb prod")]
    [InlineData("/usr/bin/time TZ=./a ls")] // the program, not the keyword: it runs the file `TZ=./a`
    public void Variables_after_time_are_read(string command) => AssertHuman("unclear", command);

    [Theory]
    [InlineData("time ls")]
    [InlineData("time CI=1 ls")]
    [InlineData("time dotnet build")]
    public void Time_with_nothing_special_is_for_the_lead(string command) => Assert.Equal(ActionRoute.Lead, Classify(command).Route);

    [Fact]
    public void What_follows_the_variables_after_time_is_still_checked() => AssertHuman("push", "time CI=1 git push origin main");
}
