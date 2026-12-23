using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Abstractions;
using AgentTeam.Server.Auth;
using AgentTeam.Server.Board;
using AgentTeam.Server.Mcp;
using AgentTeam.Server.Rest;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server;

/// <summary>
/// Single host for the REST API and MCP. Reused by `team serve` and by the tests.
/// </summary>
public static class ServerHost
{
    public static WebApplication Build(ServerOptions options)
    {
        var builder = WebApplication.CreateSlimBuilder();
        if (options.ConfigureWebHost is not null)
        {
            options.ConfigureWebHost(builder.WebHost);
        }
        else
        {
            builder.WebHost.UseUrls(options.Url);
        }

        builder.Services.Configure<JsonOptions>(o => TeamJson.Configure(o.SerializerOptions));
        // Binding errors (malformed JSON, unknown enums) as exceptions → validation_error.
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(_ => CreateStore(options));
        builder.Services.AddSingleton(sp => new TeamCore(sp.GetRequiredService<ITeamStore>(), options.Time));
        builder.Services.AddTeamMcp();
        builder.Services.AddHostedService<AdminBootstrap>();
        builder.Services.AddHostedService<QuestionExpirySweep>();

        var app = builder.Build();
        app.UseMiddleware<ErrorMapping>();
        app.UseMiddleware<Security.HostGuard>();

        HealthEndpoints.Map(app);
        BoardStaticFiles.Map(app);
        ProjectsEndpoints.Map(app);
        AgentsEndpoints.Map(app);
        var project = app.MapGroup(Routes.Project).AddEndpointFilter<AgentAuthFilter>();
        ProjectsEndpoints.MapAuthenticated(project);
        AgentsEndpoints.MapAuthenticated(project);
        MessagesEndpoints.MapAuthenticated(project);
        QuestionsEndpoints.MapAuthenticated(project);
        EventsEndpoints.MapAuthenticated(project);
        TasksEndpoints.MapAuthenticated(project);
        CommentEndpoints.MapAuthenticated(project);
        ContractsEndpoints.MapAuthenticated(project);
        ReservationsEndpoints.MapAuthenticated(project);
        BoardEndpoints.MapAuthenticated(project);
        UsageEndpoints.MapAuthenticated(project);
        RunnerLogEndpoints.MapAuthenticated(project);
        app.MapTeamMcp();
        return app;
    }

    // Singleton created by the container: it is disposed (IAsyncDisposable) when the host shuts down.
    private static ITeamStore CreateStore(ServerOptions options) =>
        options.Store?.Invoke() ?? new AgentTeam.Storage.Sqlite.SqliteTeamStore(options.DataDir);
}
