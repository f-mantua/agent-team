using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AgentTeam.Server.Rest;

/// <summary>Translates <see cref="TeamException"/> into application/problem+json with `code` (contracts/errors.md).</summary>
public sealed class ErrorMapping(RequestDelegate next, ILogger<ErrorMapping> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (TeamException ex)
        {
            await WriteAsync(context, ex.Code, ex.Message, ex.Details);
        }
        catch (BadHttpRequestException)
        {
            // Binding errors can quote arbitrary request data.
            await WriteAsync(context, ErrorCodes.ValidationError, "Invalid request.", null);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client closed the connection (e.g. interrupted long-poll): nothing to respond.
        }
        catch (Exception ex)
        {
            logger.LogError("Unhandled {ExceptionType} handling request {TraceId}", ex.GetType().Name, context.TraceIdentifier);
            await WriteAsync(context, ErrorCodes.InternalError, "Internal server error.", null);
        }
    }

    public static Task WriteAsync(HttpContext context, string code, string message, JsonObject? details)
    {
        if (context.Response.HasStarted)
        {
            return Task.CompletedTask;
        }
        var status = ErrorCatalog.HttpStatus(code);
        context.Response.Clear();
        context.Response.StatusCode = status;
        if (status == 429) context.Response.Headers.RetryAfter = details?["retryAfter"]?.ToString() ?? "1";
        context.Response.ContentType = "application/problem+json";
        var body = new JsonObject
        {
            ["type"] = $"https://agent-team.local/errors/{code}",
            ["title"] = code,
            ["status"] = status,
            ["detail"] = message,
            ["code"] = code,
            ["message"] = message,
            ["details"] = details?.DeepClone(),
        };
        return context.Response.WriteAsync(SecretRedaction.Clean(body.ToJsonString(TeamJson.Options)));
    }
}
