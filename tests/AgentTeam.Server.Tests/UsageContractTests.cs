using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests;

public class UsageContractTests
{
    [Fact]
    public void Quiet_info_round_trips()
    {
        const string json = """{"to":["a"],"type":"info","body":"FYI","noWake":true}""";
        var value = JsonSerializer.Deserialize<SendMessageRequest>(json, TeamJson.Options);
        Assert.Contains("\"noWake\":true", JsonSerializer.Serialize(value, TeamJson.Options));
    }
}
