using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Pull requests (pull_requests), their links to tasks (task_pull_requests) and the check status (pull_request_checks).</summary>
internal sealed class SqlitePullRequestRepository(SqliteDb db) : IPullRequestRepository
{
    private const string Columns =
        "project_id, id, url, repository, number, state, problem, merge_commit, merged_at, checked_at";

    public Task<PullRequest?> FindByUrlAsync(string projectId, string url) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM pull_requests WHERE project_id = $p AND url = $url", Map,
            ("$p", projectId), ("$url", url));

    public Task SaveAsync(PullRequest pullRequest) =>
        db.ExecuteAsync($"""
            INSERT INTO pull_requests ({Columns})
            VALUES ($p, $id, $url, $repository, $number, $state, $problem, $commit, $merged, $checked)
            ON CONFLICT (project_id, id) DO UPDATE SET state = excluded.state, problem = excluded.problem,
                merge_commit = excluded.merge_commit, merged_at = excluded.merged_at, checked_at = excluded.checked_at
            """,
            ("$p", pullRequest.ProjectId), ("$id", pullRequest.Id), ("$url", pullRequest.Url),
            ("$repository", pullRequest.Repository), ("$number", pullRequest.Number), ("$state", Enum(pullRequest.State)),
            ("$problem", EnumOrNull(pullRequest.Problem)), ("$commit", pullRequest.MergeCommit),
            ("$merged", DateOrNull(pullRequest.MergedAt)), ("$checked", DateOrNull(pullRequest.CheckedAt)));

    public async Task<IReadOnlyList<PullRequest>> ListLinkedAsync(string projectId) =>
        await db.QueryAsync($"""
            SELECT {Columns} FROM pull_requests p
            WHERE project_id = $p AND EXISTS (
                SELECT 1 FROM task_pull_requests l WHERE l.project_id = p.project_id AND l.pull_request_id = p.id)
            ORDER BY id
            """, Map, ("$p", projectId));

    public async Task<bool> LinkAsync(TaskPullRequest link) =>
        await db.ExecuteAsync("""
            INSERT INTO task_pull_requests (project_id, task_id, pull_request_id, linked_by, linked_at)
            VALUES ($p, $task, $pr, $by, $at)
            ON CONFLICT (project_id, task_id, pull_request_id) DO NOTHING
            """,
            ("$p", link.ProjectId), ("$task", link.TaskId), ("$pr", link.PullRequestId), ("$by", link.LinkedBy),
            ("$at", Date(link.LinkedAt))) == 1;

    public async Task<bool> UnlinkAsync(string projectId, string taskId, string pullRequestId) =>
        await db.ExecuteAsync("""
            DELETE FROM task_pull_requests WHERE project_id = $p AND task_id = $task AND pull_request_id = $pr
            """, ("$p", projectId), ("$task", taskId), ("$pr", pullRequestId)) == 1;

    public async Task<IReadOnlyList<TaskPullRequest>> ListLinksAsync(string projectId) =>
        await db.QueryAsync("""
            SELECT project_id, task_id, pull_request_id, linked_by, linked_at FROM task_pull_requests
            WHERE project_id = $p
            ORDER BY rowid
            """, r => new TaskPullRequest(r.Str("project_id"), r.Str("task_id"), r.Str("pull_request_id"), r.Str("linked_by"),
                r.Date("linked_at")), ("$p", projectId));

    public async Task<PullRequestCheckStatus> GetCheckAsync(string projectId) =>
        await db.FirstOrDefaultAsync("""
            SELECT project_id, periodic, last_success_at, last_attempt_at, last_by, last_problem FROM pull_request_checks
            WHERE project_id = $p
            """, MapCheck, ("$p", projectId)) ?? new PullRequestCheckStatus(projectId);

    public Task SaveCheckAsync(PullRequestCheckStatus status) =>
        db.ExecuteAsync("""
            INSERT INTO pull_request_checks (project_id, periodic, last_success_at, last_attempt_at, last_by, last_problem)
            VALUES ($p, $periodic, $success, $attempt, $by, $problem)
            ON CONFLICT (project_id) DO UPDATE SET periodic = excluded.periodic, last_success_at = excluded.last_success_at,
                last_attempt_at = excluded.last_attempt_at, last_by = excluded.last_by, last_problem = excluded.last_problem
            """,
            ("$p", status.ProjectId), ("$periodic", status.Periodic ? 1 : 0), ("$success", DateOrNull(status.LastSuccessAt)),
            ("$attempt", DateOrNull(status.LastAttemptAt)), ("$by", status.LastBy), ("$problem", EnumOrNull(status.LastProblem)));

    private static PullRequest Map(SqliteDataReader r)
    {
        var number = r.GetOrdinal("number");
        return new PullRequest(r.Str("project_id"), r.Str("id"), r.Str("url"), r.StrOrNull("repository"),
            r.IsDBNull(number) ? null : r.GetInt32(number))
        {
            State = r.Enum<PullRequestState>("state"),
            Problem = r.EnumOrNull<PullRequestProblem>("problem"),
            MergeCommit = r.StrOrNull("merge_commit"),
            MergedAt = r.DateOrNull("merged_at"),
            CheckedAt = r.DateOrNull("checked_at"),
        };
    }

    private static PullRequestCheckStatus MapCheck(SqliteDataReader r) => new(r.Str("project_id"))
    {
        Periodic = r.Int("periodic") == 1,
        LastSuccessAt = r.DateOrNull("last_success_at"),
        LastAttemptAt = r.DateOrNull("last_attempt_at"),
        LastBy = r.StrOrNull("last_by"),
        LastProblem = r.EnumOrNull<PullRequestCheckProblem>("last_problem"),
    };
}
