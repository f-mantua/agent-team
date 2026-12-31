using AgentTeam.Contracts;

namespace AgentTeam.Cli.Client;

/// <summary>The call about waiting notices (specs/012-answer-for-agent/contracts/answer-in-place.md).</summary>
internal static class NoticeClient
{
    public static Task<List<MessageDto>> NoticesAsync(this TeamApiClient api, string projectId, CancellationToken ct) =>
        api.GetAsync<List<MessageDto>>(Routes.Fill(Routes.MessageNotices, ("projectId", projectId)), ct);
}
