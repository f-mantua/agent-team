using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests;

public sealed class NetworkContractsTests
{
    [Theory]
    [InlineData(typeof(AssignTaskRequest), "{\"assignee\":\"dev\",\"expectedVersion\":7}", "expectedVersion")]
    [InlineData(typeof(JoinRequest), "{\"name\":\"dev\",\"role\":\"dev\",\"invitation\":\"sample\"}", "invitation")]
    [InlineData(typeof(BoardAccessRequest), "{\"write\":true}", "write")]
    public void Request_preserves_v2_fields(Type type, string json, string field)
    {
        var request = JsonSerializer.Deserialize(json, type, TeamJson.Options);
        var actual = JsonSerializer.SerializeToElement(request, type, TeamJson.Options);
        Assert.True(actual.TryGetProperty(field, out var value));
        Assert.Equal(JsonDocument.Parse(json).RootElement.GetProperty(field).GetRawText(), value.GetRawText());
    }

    [Theory]
    [InlineData("Invitations", "/api/v2/projects/{projectId}/invitations")]
    [InlineData("Sessions", "/api/v2/projects/{projectId}/sessions")]
    [InlineData("Renew", "/api/v2/projects/{projectId}/sessions/renew")]
    [InlineData("AdminRenew", "/api/v2/admin/renew")]
    public void Network_routes_are_versioned(string field, string path) =>
        Assert.Equal(path, typeof(Routes).Assembly.GetType("AgentTeam.Contracts.NetworkRoutes")?.GetField(field)?.GetRawConstantValue());
}
