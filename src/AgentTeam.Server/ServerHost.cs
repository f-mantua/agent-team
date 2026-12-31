using System.Net;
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
using Microsoft.Extensions.Logging;

namespace AgentTeam.Server;

/// <summary>
/// Single host for the REST API and MCP. Reused by `team serve` and by the tests.
/// </summary>
public static class ServerHost
{
    public static WebApplication Build(ServerOptions options)
    {
        var ip = options.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? IPAddress.Loopback :
            IPAddress.TryParse(options.Host, out var address) ? address : throw new ArgumentException("Expected an IP address.");
        if (!options.Network && (!IPAddress.IsLoopback(ip) || options.Origin != null || options.LocalCompose))
            throw new ArgumentException("External listeners require explicit network mode and TLS.");
        if (options.Network)
        {
            var origin = options.Origin;
            var cert = options.Certificate;
            if (origin is not { IsAbsoluteUri: true, Scheme: "https", AbsolutePath: "/", Query: "", Fragment: "", UserInfo: "" } ||
                cert is not { HasPrivateKey: true } || cert.NotBefore.ToUniversalTime() > DateTime.UtcNow ||
                cert.NotAfter.ToUniversalTime() <= DateTime.UtcNow || !cert.MatchesHostname(origin.IdnHost, allowCommonName: false) ||
                (options.LocalCompose && origin.Host != "127.0.0.1"))
                throw new ArgumentException("Network mode requires a valid HTTPS origin and matching TLS certificate.");
        }
        var builder = WebApplication.CreateSlimBuilder();
        // Environment and appsettings must never add unguarded listeners.
        builder.Configuration.Sources.Clear();
        // Request diagnostics include raw URLs, and MCP diagnostics can include tool arguments and results.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.None);
        builder.Logging.AddFilter("ModelContextProtocol", LogLevel.None);
        if (options.ConfigureWebHost is not null)
        {
            options.ConfigureWebHost(builder.WebHost);
        }
        else
        {
            builder.WebHost.ConfigureKestrel(server => server.Listen(ip, options.Port, endpoint =>
            {
                if (options.Network) endpoint.UseHttps(options.Certificate!);
            }));
        }

        builder.Services.Configure<JsonOptions>(o => TeamJson.Configure(o.SerializerOptions));
        // Binding errors (malformed JSON, unknown enums) as exceptions → validation_error.
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(_ => CreateStore(options));
        builder.Services.AddSingleton(sp => new TeamCore(sp.GetRequiredService<ITeamStore>(), options.Time, options.MessagesPerMinute));
        builder.Services.AddTeamMcp();
        builder.Services.AddHostedService<AdminBootstrap>();
        builder.Services.AddHostedService<QuestionExpirySweep>();
        builder.Services.AddHostedService<PermissionSweep>();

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
        PermissionsEndpoints.MapAuthenticated(project);
        EventsEndpoints.MapAuthenticated(project);
        TasksEndpoints.MapAuthenticated(project);
        CommentEndpoints.MapAuthenticated(project);
        PullRequestsEndpoints.MapAuthenticated(project);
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
