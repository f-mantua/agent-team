using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class ReservationServiceTests
{
    [Theory]
    [InlineData("src/auth/**", "src/auth/login.cs", true)]
    [InlineData("src/auth/login.cs", "src/auth/**", true)]
    [InlineData("src/a/**", "src/b/**", false)]
    [InlineData("src/auth/**", "src/auth/**", true)]
    [InlineData("src/auth/login.cs", "src/auth/login.cs", true)]
    [InlineData("src/auth/login.cs", "src/auth/logout.cs", false)]
    [InlineData("src/**/*.cs", "src/auth/login.cs", true)]
    [InlineData("src/**/*.cs", "docs/readme.md", false)]
    [InlineData("./src/x.cs", "src/x.cs", true)]
    [InlineData("src\\x.cs", "src/x.cs", true)]
    public void Pattern_overlap(string a, string b, bool expected) =>
        Assert.Equal(expected, PatternOverlap.Overlaps(a, b));

    [Fact]
    public async Task Conflicting_reservation_reports_owner_patterns_and_expiry()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("dev-2", "dev", "default"));
        var mine = await t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["src/auth/**"], Reason = "login" });
        Assert.Equal(t.H.Time.GetUtcNow().AddMinutes(120), mine.ExpiresAt);
        Assert.True(mine.Active);

        var ex = await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Reservations.ReserveAsync(t["dev-2"], new ReserveFilesRequest { Patterns = ["docs/**", "src/auth/login.cs"] }));

        Assert.Equal(ErrorCodes.ReservationConflict, ex.Code);
        var conflict = ex.Details!["conflicts"]![0]!;
        Assert.Equal("dev-1", conflict["agent"]!.GetValue<string>());
        Assert.Equal("src/auth/**", conflict["patterns"]![0]!.GetValue<string>());
        Assert.Contains(await t.Core.Events.ListAsync(t.ProjectId, null, 1000), e => e.Kind == EventKinds.ReservationConflict);
    }

    [Fact]
    public async Task Own_overlapping_and_disjoint_reservations_are_allowed()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("dev-2", "dev", "default"));
        await t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["src/auth/**"] });
        await t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["src/auth/login.cs"] });
        await t.Core.Reservations.ReserveAsync(t["dev-2"], new ReserveFilesRequest { Patterns = ["src/cart/**"] });
        Assert.Equal(3, (await t.Core.Reservations.ListAsync(t["human"])).Count);
    }

    [Fact]
    public async Task Expired_or_released_reservations_do_not_conflict()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("dev-2", "dev", "default"));
        var r1 = await t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["a/**"], TtlMinutes = 10 });
        var r2 = await t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["b/**"] });

        t.H.Time.Advance(TimeSpan.FromMinutes(11));
        await t.Core.Reservations.ReleaseAsync(t["dev-1"], r2.Id);

        await t.Core.Reservations.ReserveAsync(t["dev-2"], new ReserveFilesRequest { Patterns = ["a/x.cs", "b/y.cs"] });
        Assert.DoesNotContain(await t.Core.Reservations.ListAsync(t["human"]), r => r.Id == r1.Id);
        Assert.Contains(await t.Core.Events.ListAsync(t.ProjectId, null, 1000), e => e.Kind == EventKinds.ReservationReleased);
    }

    [Fact]
    public async Task Only_owner_or_human_can_release_and_inputs_are_validated()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("dev-2", "dev", "default"));
        var r = await t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["src/**"] });

        Assert.Equal(ErrorCodes.Unauthorized, (await Assert.ThrowsAsync<TeamException>(() => t.Core.Reservations.ReleaseAsync(t["dev-2"], r.Id))).Code);
        await t.Core.Reservations.ReleaseAsync(t["human"], r.Id);
        await t.Core.Reservations.ReleaseAsync(t["human"], r.Id);
        Assert.Equal(ErrorCodes.ReservationNotFound, (await Assert.ThrowsAsync<TeamException>(() => t.Core.Reservations.ReleaseAsync(t["dev-1"], "01JDQ000000000000000000000"))).Code);
        Assert.Equal(ErrorCodes.ValidationError, (await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = [] }))).Code);
        Assert.Equal(ErrorCodes.ValidationError, (await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Reservations.ReserveAsync(t["dev-1"], new ReserveFilesRequest { Patterns = ["x"], TtlMinutes = 0 }))).Code);
    }
}
