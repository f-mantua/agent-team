using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AgentTeam.Server.Rest;

/// <summary>Traduce <see cref="TeamException"/> in application/problem+json con `code` (contracts/errors.md).</summary>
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
        catch (BadHttpRequestException ex)
        {
            // JSON malformato, enum sconosciuto, parametro di query non valido.
            var reason = ex.InnerException?.Message ?? ex.Message;
            await WriteAsync(context, ErrorCodes.ValidationError, $"Richiesta non valida: {reason}", null);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Il client ha chiuso la connessione (es. long-poll interrotto): niente da rispondere.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Errore non gestito su {Path}", context.Request.Path);
            await WriteAsync(context, ErrorCodes.InternalError, "Errore interno del server.", null);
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
        return context.Response.WriteAsync(body.ToJsonString(TeamJson.Options));
    }
}
