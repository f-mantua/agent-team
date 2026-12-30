namespace AgentTeam.FakeCli;

/// <summary>What `gh api -i` prints, in the form recorded in specs/011-task-pull-requests/research.md.</summary>
public static class GhAnswers
{
    public const string Commit = "51fc89d6cff5b8031c83bb65f766a2aec27c7a4b";

    /// <summary>A pull request that GitHub shows.</summary>
    public static string PullRequest(string state, bool draft = false, bool merged = false) => Response("200 OK",
        $$"""
        {"number":1,"state":"{{state}}","draft":{{(draft ? "true" : "false")}},"merged":{{(merged ? "true" : "false")}},"merged_at":{{(merged ? "\"2026-12-30T13:39:17Z\"" : "null")}},"merge_commit_sha":"{{Commit}}"}
        """);

    public static string Response(string status, string body) =>
        $"HTTP/2.0 {status}\r\nContent-Type: application/json; charset=utf-8\r\nX-Github-Media-Type: github.v3\r\n\r\n{body}";
}
