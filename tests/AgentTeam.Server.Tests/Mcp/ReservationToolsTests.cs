using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

public class ReservationToolsTests
{
    [Fact]
    public async Task Reserve_list_conflict_and_release()
    {
        await using var app = await TestApp.StartAsync();
        var (_, dev, tester) = await app.TwoAgentsAsync();
        await using var _ = dev;
        await using var __ = tester;

        var r = (await dev.CallAsync(McpToolNames.ReserveFiles, new { patterns = new[] { "src/login/**" }, reason = "login", ttlMinutes = 30 }))
            .Ok<ReservationDto>();
        Assert.Equal("dev-1", r.Agent);
        Assert.True(r.Active);
        Assert.Equal("login", r.Reason);

        var error = (await tester.CallAsync(McpToolNames.ReserveFiles, new { patterns = new[] { "src/login/form.cs" } }))
            .Error(ErrorCodes.ReservationConflict);
        var conflict = error.Details!["conflicts"]!.AsArray()[0]!;
        Assert.Equal("dev-1", conflict["agent"]!.GetValue<string>());
        Assert.Equal("src/login/**", conflict["patterns"]!.AsArray()[0]!.GetValue<string>());
        Assert.NotNull(conflict["expiresAt"]);

        Assert.Equal(r.Id, Assert.Single((await tester.CallAsync(McpToolNames.ListReservations)).Ok<List<ReservationDto>>()).Id);
        (await tester.CallAsync(McpToolNames.ReleaseFiles, new { reservationId = r.Id })).Error(ErrorCodes.Unauthorized);
        var remaining = (await dev.CallAsync(McpToolNames.ReleaseFiles, new { reservationId = r.Id })).Ok<List<ReservationDto>>();
        Assert.Empty(remaining);
        (await dev.CallAsync(McpToolNames.ReleaseFiles, new { reservationId = "01NORESERVATION00000000000" })).Error(ErrorCodes.ReservationNotFound);
        (await dev.CallAsync(McpToolNames.ReserveFiles, new { patterns = Array.Empty<string>() })).Error(ErrorCodes.ValidationError);
        (await dev.CallAsync(McpToolNames.ReserveFiles, new { patterns = new[] { "a" }, ttlMinutes = 0 })).Error(ErrorCodes.ValidationError);
    }
}
