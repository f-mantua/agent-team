using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.Server.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Rest;

public static class MessagesEndpoints
{
    public const int MaxWaitSeconds = 120;

    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/messages", async Task<Results<Created<MessageDto>, Ok<MessageDto>>> (
            string projectId, SendMessageRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var res = await core.Messaging.SendAsync(http.Caller(), request, ct);
            return res.Created
                ? TypedResults.Created(Routes.Fill(Routes.Message, ("projectId", projectId), ("messageId", res.Message.Id)), res.Message)
                : TypedResults.Ok(res.Message);
        });

        project.MapGet("/inbox", (bool? unackedOnly, int? limit, bool? ack, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Messaging.InboxAsync(http.Caller(), unackedOnly ?? true, limit ?? 50, ack ?? false, ct));

        project.MapGet("/inbox/wait", async Task<Results<Ok<IReadOnlyList<MessageDto>>, NoContent>> (
            int? timeoutSeconds, HttpContext http, TeamCore core, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            var seconds = timeoutSeconds ?? 60;
            if (seconds is < 1 or > MaxWaitSeconds)
            {
                throw TeamException.Validation($"timeoutSeconds must be between 1 and {MaxWaitSeconds}.", ("field", "timeoutSeconds"));
            }
            var messages = await Shutdown.GuardAsync(lifetime, ct,
                token => core.Messaging.WaitAsync(http.Caller(), TimeSpan.FromSeconds(seconds), token));
            return messages.Count == 0 ? TypedResults.NoContent() : TypedResults.Ok(messages);
        });

        project.MapPost("/messages/{messageId}/ack", async (string messageId, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Messaging.AckAsync(http.Caller(), [messageId], ct);
            return TypedResults.NoContent();
        });

        project.MapPost("/messages/ack", async (AckRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            await core.Messaging.AckAsync(http.Caller(), request.Ids ?? [], ct);
            return TypedResults.NoContent();
        });

        project.MapGet("/messages/{messageId}", (string messageId, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Messaging.GetAsync(http.Caller(), messageId, ct));

        project.MapGet("/threads/{thread}", (string thread, string? replyTo, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Messaging.GetThreadAsync(http.Caller(), thread, ct, replyTo));
    }
}
