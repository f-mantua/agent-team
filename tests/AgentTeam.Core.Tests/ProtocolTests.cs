using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;
using Json.Schema;

namespace AgentTeam.Core.Tests;

/// <summary>Protocol 1.1 (docs/protocol/v1.md §3, §9; specs/002-web-board/contracts/protocol-1.1.md).</summary>
public class ProtocolTests
{
    private static readonly JsonSchema Schema =
        JsonSchema.FromFile(Path.Combine(AppContext.BaseDirectory, "message.schema.json"));

    private static JsonObject CommentMessage(string protocolVersion) => new()
    {
        ["id"] = "01JDQ4M8ZKX3V2R7T9N5B6C1HE",
        ["protocolVersion"] = protocolVersion,
        ["projectId"] = "01JDQ3Y0A1B2C3D4E5F6G7H8J9",
        ["from"] = "human",
        ["to"] = new JsonArray("dev-1"),
        ["type"] = "comment",
        ["thread"] = "task-T-3",
        ["priority"] = "normal",
        ["body"] = "[T-3 Login] please add a test",
        ["refs"] = new JsonArray(new JsonObject { ["kind"] = "task", ["value"] = "T-3" }),
        ["createdAt"] = "2026-11-28T10:00:00Z",
    };

    private static bool Valid(JsonObject message) =>
        Schema.Evaluate(JsonDocument.Parse(message.ToJsonString()).RootElement).IsValid;

    [Fact]
    public void Current_protocol_version_is_1_1() => Assert.Equal("1.1", Protocol.Version);

    [Fact]
    public void Comment_type_serializes_as_comment()
    {
        Assert.Equal("\"comment\"", JsonSerializer.Serialize(MessageType.Comment, TeamJson.Options));
        Assert.Equal(MessageType.Comment, JsonSerializer.Deserialize<MessageType>("\"comment\"", TeamJson.Options));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.1")]
    public void Schema_accepts_comment_messages_of_both_minor_versions(string version) =>
        Assert.True(Valid(CommentMessage(version)));

    [Theory]
    [InlineData("2.0")]
    [InlineData("1.2")]
    [InlineData("1.10")]
    public void Schema_rejects_unknown_protocol_versions(string version) =>
        Assert.False(Valid(CommentMessage(version)));

    [Fact]
    public void New_messages_carry_the_current_version_and_stored_ones_keep_theirs()
    {
        var fresh = new Message("01JDQ4M8ZKX3V2R7T9N5B6C1HE", "p", "human", ["dev-1"], ["dev-1@default"], MessageType.Info,
            "t", null, Priority.Normal, "hi", [], null, DateTimeOffset.UnixEpoch);
        var old = fresh with { ProtocolVersion = "1.0" };

        Assert.Equal("1.1", fresh.ToDto().ProtocolVersion);
        Assert.Equal("1.0", old.ToDto().ProtocolVersion);
    }
}
