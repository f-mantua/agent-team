using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using AgentTeam.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

namespace AgentTeam.Server.Mcp;

/// <summary>
/// Server MCP nello stesso processo dell'API (research.md R2): Streamable HTTP stateful su
/// <see cref="Routes.Mcp"/>. Il progetto è fissato dalla route all'initialize della sessione.
/// </summary>
public static class McpSetup
{
    /// <summary>Opzioni JSON dei tool: come TeamJson (camelCase, enum stringa), con resolver per gli schemi.</summary>
    public static JsonSerializerOptions ToolJson { get; } = new(TeamJson.Options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    public static IServiceCollection AddTeamMcp(this IServiceCollection services)
    {
        services.AddSingleton<McpSessions>();
        services.AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "agent-team", Version = Protocol.Version };
            })
            .WithHttpTransport(o =>
            {
                o.SessionMode = HttpServerSessionMode.Stateful;
                o.ConfigureSessionOptions = (http, options, _) =>
                {
                    var projectId = http.GetRouteValue("projectId") as string ?? "";
                    http.RequestServices.GetRequiredService<McpSessions>().Register(options, projectId);
                    return Task.CompletedTask;
                };
            })
            .WithTools<AgentTools>(ToolJson)
            .WithTools<MessagingTools>(ToolJson);
        return services;
    }

    public static void MapTeamMcp(this IEndpointRouteBuilder app) => app.MapMcp(Routes.Mcp);
}
