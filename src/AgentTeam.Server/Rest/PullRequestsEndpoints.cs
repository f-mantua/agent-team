using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentTeam.Server.Rest;

/// <summary>Pull requests on tasks, for any member; board links only read (specs/011-task-pull-requests/contracts/pull-requests.md).</summary>
public static class PullRequestsEndpoints
{
    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapGet("/pull-requests", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.PullRequests.ListAsync(http.Caller(), ct)).AllowBoardLink();
        project.MapPost("/pull-requests/link", (PullRequestLinkRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.PullRequests.LinkAsync(http.Caller(), request, ct));
        project.MapPost("/pull-requests/unlink", (PullRequestLinkRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.PullRequests.UnlinkAsync(http.Caller(), request, ct));
        project.MapPost("/pull-requests/reports", (PullRequestReportRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.MergeReports.RecordAsync(http.Caller(), request, ct));
    }
}
