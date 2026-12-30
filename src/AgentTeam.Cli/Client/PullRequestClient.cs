using AgentTeam.Contracts;

namespace AgentTeam.Cli.Client;

/// <summary>The calls about pull requests and released tasks (specs/011-task-pull-requests/contracts/pull-requests.md).</summary>
internal static class PullRequestClient
{
    public static Task<PullRequestListDto> ListPullRequestsAsync(this TeamApiClient api, string projectId, CancellationToken ct) =>
        api.GetAsync<PullRequestListDto>(Path(Routes.PullRequests, projectId), ct);

    public static Task<LinkedPullRequestDto> LinkPullRequestAsync(this TeamApiClient api, string projectId, PullRequestLinkRequest request, CancellationToken ct) =>
        api.PostAsync<LinkedPullRequestDto>(Path(Routes.PullRequestLink, projectId), request, ct);

    public static Task<LinkedPullRequestDto> UnlinkPullRequestAsync(this TeamApiClient api, string projectId, PullRequestLinkRequest request, CancellationToken ct) =>
        api.PostAsync<LinkedPullRequestDto>(Path(Routes.PullRequestUnlink, projectId), request, ct);

    public static Task<List<TaskDto>> ReleaseTasksAsync(this TeamApiClient api, string projectId, IReadOnlyList<string> tasks, CancellationToken ct) =>
        api.PostAsync<List<TaskDto>>(Path(Routes.TasksRelease, projectId), new ReleaseTasksRequest { Tasks = tasks }, ct);

    public static Task<PullRequestReportDto> ReportPullRequestsAsync(this TeamApiClient api, string projectId, PullRequestReportRequest report, CancellationToken ct) =>
        api.PostAsync<PullRequestReportDto>(Path(Routes.PullRequestReports, projectId), report, ct);

    private static string Path(string route, string projectId) => Routes.Fill(route, ("projectId", projectId));
}
