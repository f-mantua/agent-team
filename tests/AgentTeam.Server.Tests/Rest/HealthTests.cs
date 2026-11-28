using System.Net.Http.Json;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace AgentTeam.Server.Tests.Rest;

public class HealthTests
{
    [Fact]
    public async Task Health_reports_status_and_protocol_version()
    {
        await using var app = await TestApp.StartAsync();

        var health = await app.Client.GetFromJsonAsync<HealthDto>(Routes.Health, TeamJson.Options);

        Assert.Equal("ok", health!.Status);
        Assert.Equal(Protocol.Version, health.ProtocolVersion);
        Assert.False(string.IsNullOrEmpty(health.Version));
    }

    [Theory]
    [InlineData(ErrorCodes.ValidationError, 400)]
    [InlineData(ErrorCodes.MessageTooLarge, 413)]
    [InlineData(ErrorCodes.Unauthorized, 401)]
    [InlineData(ErrorCodes.BroadcastForbidden, 403)]
    [InlineData(ErrorCodes.RecipientNotFound, 404)]
    [InlineData(ErrorCodes.TaskAlreadyClaimed, 409)]
    [InlineData(ErrorCodes.InternalError, 500)]
    public async Task Team_errors_become_problem_json_with_code_and_status(string code, int status)
    {
        await using var app = await TestApp.StartAsync(a =>
            a.MapGet("/test/error", () => Results.Problem())
             .AddEndpointFilter((_, _) => throw new TeamException(code, "messaggio di prova")));

        var res = await app.Client.GetAsync("/test/error");

        var error = await HttpAssert.ErrorAsync(res, status, code);
        Assert.Equal("messaggio di prova", error.Message);
    }

    [Fact]
    public async Task Unexpected_exceptions_become_internal_error()
    {
        await using var app = await TestApp.StartAsync(a =>
            a.MapGet("/test/boom", (Func<string>)(() => throw new InvalidOperationException("boom"))));

        await HttpAssert.ErrorAsync(await app.Client.GetAsync("/test/boom"), 500, ErrorCodes.InternalError);
    }
}
