using AgentTeam.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class HealthEndpoints
{
    public static string Version => BuildInfo.Version;

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet(Routes.Health, () => TypedResults.Ok(new HealthDto("ok", Version, Protocol.Version)));
}
