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

    private static bool BoardCanSend(SendMessageRequest request) =>
        request.Thread is null && request.ReplyTo is null &&
        !string.IsNullOrWhiteSpace(request.IdempotencyKey) &&
        (request.Type == MessageType.Directive ||
         request is { Type: MessageType.Info, Priority: Priority.Normal, NoWake: not true });

    public static void MapAuthenticated(RouteGroupBuilder project)
    {
        project.MapPost("/messages", async Task<Results<Created<MessageDto>, Ok<MessageDto>>> (
            string projectId, SendMessageRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            if (http.CallerTokenKind() == TokenKind.Write && !BoardCanSend(request))
                throw TeamException.Of(ErrorCodes.DirectiveForbidden,
                    "Board sends require a directive or normal message with an idempotency key. Omit thread and replyTo.");
            var res = await core.Messaging.SendAsync(http.Caller(), request, ct);
            return res.Created
                ? TypedResults.Created(Routes.Fill(Routes.Message, ("projectId", projectId), ("messageId", res.Message.Id)), res.Message)
                : TypedResults.Ok(res.Message);
        }).WithMetadata(new WriteAllowed());

        project.MapPost("/messages/quiet", async (SendMessageRequest request, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            if (request.NoWake != true) throw TeamException.Validation("Quiet delivery requires noWake.");
            return (await core.Messaging.SendAsync(http.Caller(), request, ct)).Message;
        });
        project.MapGet("/inbox", (bool? managed, bool? unackedOnly, int? limit, bool? ack, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Messaging.InboxAsync(http.Caller(), unackedOnly ?? true, limit ?? 50, ack ?? false, ct, managed ?? false));

        project.MapGet("/inbox/wait", async Task<Results<Ok<IReadOnlyList<MessageDto>>, NoContent>> (
            int? timeoutSeconds, bool? managed, HttpContext http, TeamCore core, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            var seconds = timeoutSeconds ?? 60;
            if (seconds is < 1 or > MaxWaitSeconds)
            {
                throw TeamException.Validation($"timeoutSeconds must be between 1 and {MaxWaitSeconds}.", ("field", "timeoutSeconds"));
            }
            var messages = await Shutdown.GuardAsync(lifetime, ct,
                token => core.Sessions.DuringAsync(http.Caller().ProjectId, http.Bearer()!, false, token,
                    active => core.Messaging.WaitAsync(http.Caller(), TimeSpan.FromSeconds(seconds), active, managed ?? false)));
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

        project.MapGet("/messages/notices", (HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Messaging.NoticesAsync(http.Caller(), ct));

        project.MapGet("/messages/{messageId}", (string messageId, HttpContext http, TeamCore core, CancellationToken ct) =>
            core.Messaging.GetAsync(http.Caller(), messageId, ct));

        // ?replyTo= with no value binds to null: read the raw query so it stays a validation_error (T-14 QA); a repeated
        // filter is a client bug too, never one of its values (pr-t14 review 3).
        project.MapGet("/threads/{thread}", (string thread, HttpContext http, TeamCore core, CancellationToken ct) =>
        {
            var given = http.Request.Query.TryGetValue("replyTo", out var replyTo);
            if (given && replyTo.Count > 1)
            {
                throw TeamException.Of(ErrorCodes.ValidationError, "replyTo must be given once.", ("field", "replyTo"));
            }
            return core.Messaging.GetThreadAsync(http.Caller(), thread, ct, given ? replyTo.ToString() : null);
        });
    }
}
