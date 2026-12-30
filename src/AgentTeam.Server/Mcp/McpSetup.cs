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
/// MCP server in the same process as the API (research.md R2): stateful Streamable HTTP on
/// <see cref="Routes.Mcp"/>. The project is fixed by the route at the session's initialize.
/// </summary>
public static class McpSetup
{
    /// <summary>JSON options for tools: like TeamJson (camelCase, string enums), with a resolver for the schemas.</summary>
    public static JsonSerializerOptions ToolJson { get; } = new(TeamJson.Options) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    public const string ProjectRouteKey = "projectId";

    public static IServiceCollection AddTeamMcp(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<McpSessions>();
        services.AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "agent-team", Version = Protocol.Version };
                o.ServerInstructions = ServerInstructions.Text;
                o.Filters.Request.CallToolFilters.Add(McpErrors.Filter);
            })
            .WithHttpTransport(o =>
            {
                o.SessionMode = HttpServerSessionMode.Stateful;
                o.ConfigureSessionOptions = (http, options, _) =>
                {
                    var projectId = http.GetRouteValue(ProjectRouteKey) as string ?? "";
                    http.RequestServices.GetRequiredService<McpSessions>().Register(options, projectId);
                    return Task.CompletedTask;
                };
            })
            .WithTools<AgentTools>(ToolJson)
            .WithTools<UsageTools>(ToolJson)
            .WithTools<MessagingTools>(ToolJson)
            .WithTools<QuestionTools>(ToolJson)
            .WithTools<PermissionTools>(ToolJson)
            .WithTools<TaskTools>(ToolJson)
            .WithTools<CommentTools>(ToolJson)
            .WithTools<PullRequestTools>(ToolJson)
            .WithTools<ContractTools>(ToolJson)
            .WithTools<ReservationTools>(ToolJson);
        return services;
    }

    public static void MapTeamMcp(this IEndpointRouteBuilder app) => app.MapMcp(Routes.Mcp);
}
