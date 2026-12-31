using AgentTeam.Cli.Client;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.PullRequests;

/// <summary>What a check did.</summary>
/// <param name="Read">How many pull requests were read; 0 when there was none to read or a problem stopped the check.</param>
internal sealed record PullRequestCheckOutcome(int Read, PullRequestCheckProblem? Problem, PullRequestReportDto Changed);

/// <summary>One check: reads the linked pull requests with <paramref name="reader"/> and reports to the server, which applies the rule.</summary>
/// <param name="reader">Null when `gh` is missing.</param>
internal sealed class PullRequestCheck(TeamApiClient api, string projectId, GitHubReader? reader)
{
    /// <summary>Checks the pull requests on github.com in one of these states. With none, GitHub is not contacted and nothing is reported.</summary>
    public async Task<PullRequestCheckOutcome> RunAsync(Func<PullRequestState, bool> wanted, CancellationToken ct)
    {
        var linked = (await api.ListPullRequestsAsync(projectId, ct)).PullRequests.Where(p => p.Repository is not null && wanted(p.State)).ToList();
        if (linked.Count == 0)
        {
            return new PullRequestCheckOutcome(0, null, new PullRequestReportDto());
        }
        var report = reader is null
            ? new PullRequestReportRequest { Problem = PullRequestCheckProblem.GhMissing }
            : await reader.ReadAsync(linked, ct);
        return new PullRequestCheckOutcome(report.Results?.Count ?? 0, report.Problem, await api.ReportPullRequestsAsync(projectId, report, ct));
    }
}
