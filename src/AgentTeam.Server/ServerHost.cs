using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Testing;
using AgentTeam.Server.Auth;
using AgentTeam.Server.Mcp;
using AgentTeam.Server.Rest;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace AgentTeam.Server;

/// <summary>
/// Host unico di REST API e MCP. Riusato da `team serve` e dai test.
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
            builder.WebHost.UseUrls($"http://127.0.0.1:{options.Port}");
        }

        builder.Services.Configure<JsonOptions>(o => TeamJson.Configure(o.SerializerOptions));
        // Errori di binding (JSON malformato, enum sconosciuti) come eccezioni → validation_error.
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(_ => CreateStore(options));
        builder.Services.AddSingleton(sp => new TeamCore(sp.GetRequiredService<ITeamStore>(), options.Time));
        builder.Services.AddTeamMcp();

        var app = builder.Build();
        app.UseMiddleware<ErrorMapping>();

        HealthEndpoints.Map(app);
        ProjectsEndpoints.Map(app);
        AgentsEndpoints.Map(app);
        var project = app.MapGroup(Routes.Project).AddEndpointFilter<AgentAuthFilter>();
        ProjectsEndpoints.MapAuthenticated(project);
        AgentsEndpoints.MapAuthenticated(project);
        MessagesEndpoints.MapAuthenticated(project);
        QuestionsEndpoints.MapAuthenticated(project);
        EventsEndpoints.MapAuthenticated(project);
        TasksEndpoints.MapAuthenticated(project);
        ContractsEndpoints.MapAuthenticated(project);
        ReservationsEndpoints.MapAuthenticated(project);
        app.MapTeamMcp();
        return app;
    }

    private static ITeamStore CreateStore(ServerOptions options)
    {
        if (options.UseInMemoryStore)
        {
            return new InMemoryTeamStore();
        }
        // Singleton creato dal container: viene disposto (IAsyncDisposable) alla chiusura dell'host.
        return new AgentTeam.Storage.Sqlite.SqliteTeamStore(options.DataDir);
    }
}
