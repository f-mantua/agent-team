using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class ReservationsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/reservations", async (string projectId, ReserveFilesRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var r = await core.Reservations.ReserveAsync(http.Caller(), request, ct);
            return TypedResults.Created(Routes.Fill(Routes.Reservation, ("projectId", projectId), ("reservationId", r.Id)), r);
        });
        project.MapGet("/reservations", (HttpContext http, TeamCore core, CancellationToken ct) => core.Reservations.ListAsync(http.Caller(), ct));
        project.MapDelete("/reservations/{reservationId}", async (string reservationId, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Reservations.ReleaseAsync(http.Caller(), reservationId, ct);
            return TypedResults.NoContent();
        });
    }
}
