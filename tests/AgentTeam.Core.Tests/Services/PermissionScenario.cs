using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

/// <summary>Shared setup of the permission tests: a team with leads at work, and the calls of the agent, the leads and the human.</summary>
internal static class PermissionScenario
{
    public const string RequestText = "tool \"Bash\", input command=\"make tools\", in \"/w\"";

    /// <summary>Two teams with a lead each; the leads are at work, so available.</summary>
    public static async Task<Team1> TeamAsync(CoreHarness? h = null)
    {
        var t = await Team1.CreateAsync(h ?? new CoreHarness(), ("dev", "dev", "default"), ("dev-2", "dev", "default"), ("tl", "lead", "default"),
            ("tl-2", "lead", "default"), ("other-lead", "lead", "backend"));
        await SetLeadsAsync(t, AgentStatus.Busy, "tl", "tl-2", "other-lead");
        return t;
    }

    /// <summary>Busy: a sign of life. Idle: stopped, no longer available once the grace of 10 s is over.</summary>
    public static async Task SetLeadsAsync(Team1 t, AgentStatus status, params string[] leads)
    {
        foreach (var lead in leads)
        {
            await t.Core.Agents.SetStatusAsync(t[lead], status);
        }
    }

    public static Task<PermissionDto> AskAsync(Team1 t, PermissionRoute route = PermissionRoute.Lead, string agent = "dev", string? category = null) =>
        t.Core.Permissions.CreateAsync(t[agent], new CreatePermissionRequest
        {
            Tool = "Bash",
            Request = RequestText,
            Route = route,
            Reason = category is null ? "not in the rules" : "it sends commits",
            Category = category,
        });

    public static Task<PermissionDto> AnswerAsync(Team1 t, string by, string id, PermissionVerdict verdict, string? reason = "needed for the task") =>
        t.Core.Permissions.AnswerAsync(t[by], id, verdict, reason);

    public static Task<PermissionDto> PollAsync(Team1 t, string id) => t.Core.Permissions.GetAsync(t["dev"], id);

    public static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<TeamException>(act)).Code;

    public static async Task<IReadOnlyList<MessageDto>> InboxAsync(Team1 t, string agent) => await t.Core.Messaging.InboxAsync(t[agent]);

    public static async Task<MessageDto> HumanQuestionAsync(Team1 t) =>
        Assert.Single(await InboxAsync(t, "human"), m => m.Type == MessageType.Question);

    /// <summary>What told the human that the request's question is closed without an answer.</summary>
    public static async Task<List<MessageDto>> ExpiryNoticesAsync(Team1 t, PermissionDto p) =>
        [.. (await InboxAsync(t, "human")).Where(m => m.Body == ExpiryNotice.Body(p.QuestionId!))];

    public static async Task<List<string>> EventsAsync(Team1 t) =>
        [.. (await t.Core.Events.ListAsync(t.ProjectId, null, 1000)).Where(e => e.Kind.StartsWith("permission.", StringComparison.Ordinal)).Select(e => e.Kind)];
}
