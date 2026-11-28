using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

public static class AgentsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapGet("/agents/me", (HttpContext http, TeamCore core) => core.Agents.ToDto(http.Caller()));
    }
}
