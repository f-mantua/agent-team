using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.TestSupport;

public static class PullRequestStates
{
    /// <summary>The address of the pull request with this number in the repository used by the tests.</summary>
    public static string UrlOf(int number) => $"https://github.com/o/r/pull/{number}";

    /// <summary>Stores what a check would have read about a linked pull request.</summary>
    public static Task<bool> SetPullRequestAsync(this ITeamStore store, string projectId, int number, PullRequestState state,
        PullRequestProblem? problem = null) =>
        store.WriteAsync(async s =>
        {
            var known = (await s.PullRequests.FindByUrlAsync(projectId, UrlOf(number)))!;
            await s.PullRequests.SaveAsync(known with { State = state, Problem = problem });
            return true;
        });

    /// <summary>Stores the project's check status.</summary>
    public static Task<bool> SetCheckAsync(this ITeamStore store, PullRequestCheckStatus status) =>
        store.WriteAsync(async s =>
        {
            await s.PullRequests.SaveCheckAsync(status);
            return true;
        });
}
