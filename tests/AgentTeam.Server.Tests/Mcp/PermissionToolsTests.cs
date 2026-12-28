using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Mcp;

/// <summary>010: a lead answers permission requests over MCP as with `team permission`.</summary>
public class PermissionToolsTests
{
    [Fact]
    public async Task A_lead_lists_and_answers_the_requests_of_its_team()
    {
        await using var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        await using var lead = await app.ConnectMcpAsync(pid);
        await lead.JoinMcpAsync("tl", role: "lead");
        (await lead.CallAsync(McpToolNames.SetStatus, new { status = "busy" })).Ok<AgentDto>();
        await using var dev = await app.ConnectMcpAsync(pid);
        await dev.JoinMcpAsync("dev-1");
        var asking = app.ClientWithToken(app.Tokens[(pid, "dev-1")]);
        var p = await (await asking.PostJsonAsync(Api.P(Routes.Permissions, pid), new CreatePermissionRequest
        {
            Tool = "Bash", Request = "tool \"Bash\", input command=\"make\", in \"/w\"", Route = PermissionRoute.Lead, Reason = "not in the rules",
        })).ReadAsync<PermissionDto>();

        Assert.Equal(p.Id, Assert.Single((await lead.CallAsync(McpToolNames.ListPermissions)).Ok<List<PermissionDto>>()).Id);
        (await dev.CallAsync(McpToolNames.AnswerPermission, new { permissionId = p.Id, verdict = "approve", reason = "mine" })).Error(ErrorCodes.Forbidden);
        (await lead.CallAsync(McpToolNames.AnswerPermission, new { permissionId = p.Id, verdict = "approve", reason = "" })).Error(ErrorCodes.ValidationError);
        (await lead.CallAsync(McpToolNames.AnswerPermission, new { permissionId = p.Id, verdict = "block", reason = "x" })).Error(ErrorCodes.ValidationError);

        var approved = (await lead.CallAsync(McpToolNames.AnswerPermission, new { permissionId = p.Id, verdict = "approve", reason = "needed" }))
            .Ok<PermissionDto>();

        Assert.Equal(PermissionState.Undo, approved.State);
        await asking.PostAsync(Api.P(Routes.PermissionCancel, pid, ("permissionId", p.Id)), null, TestContext.Current.CancellationToken);
        Assert.Empty((await lead.CallAsync(McpToolNames.ListPermissions)).Ok<List<PermissionDto>>());
        Assert.Single((await lead.CallAsync(McpToolNames.ListPermissions, new { open = false })).Ok<List<PermissionDto>>());
    }
}
