using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class ReservationCommandsTests
{
    [Fact]
    public async Task Reserve_list_and_release()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");

        var reserved = (await h.RunAsync("--as", "dev-1", "reserve", "src/auth/**", "docs/auth.md", "--reason", "login", "--ttl", "30", "--json"))
            .Json<ReservationDto>();
        var human = await h.RunAsync("reservations");
        var list = (await h.RunAsync("reservations", "--json")).Json<List<ReservationDto>>();
        var release = await h.RunAsync("--as", "dev-1", "release", reserved.Id);
        var after = (await h.RunAsync("reservations", "--json")).Json<List<ReservationDto>>();

        Assert.Equal(["src/auth/**", "docs/auth.md"], reserved.Patterns);
        Assert.Equal("login", reserved.Reason);
        Assert.InRange(reserved.ExpiresAt - reserved.CreatedAt, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(31));
        Assert.Contains("dev-1", human.Out);
        Assert.Contains("src/auth/**", human.Out);
        Assert.Equal([reserved.Id], list.Where(r => r.Active).Select(r => r.Id));
        Assert.Equal(0, release.ExitCode);
        Assert.DoesNotContain(after, r => r.Active);
    }

    [Fact]
    public async Task Reserve_conflict_shows_who_holds_the_files_and_until_when()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");
        var held = (await h.RunAsync("--as", "dev-1", "reserve", "src/auth/**", "--json")).Json<ReservationDto>();

        var res = await h.RunAsync("--as", "tester", "reserve", "src/auth/login.cs");
        var json = await h.RunAsync("--as", "tester", "reserve", "src/auth/login.cs", "--json");
        var notOwner = await h.RunAsync("--as", "tester", "release", held.Id);
        var unknown = await h.RunAsync("release", "nope");

        Assert.Equal(5, res.ExitCode);
        Assert.StartsWith("error[reservation_conflict]", res.Error);
        Assert.Contains("dev-1", res.Error);
        Assert.Contains("src/auth/**", res.Error);
        Assert.Contains(held.ExpiresAt.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), res.Error);
        Assert.Equal(5, json.ExitCode);
        Assert.Contains("conflicts", json.Out);
        Assert.Equal(3, notOwner.ExitCode);
        Assert.Equal(4, unknown.ExitCode);
    }
}
