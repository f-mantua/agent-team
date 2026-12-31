using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;
using AgentTeam.Core.Services;
using AgentTeam.Core.Tests.Contracts;
using Json.Schema;

namespace AgentTeam.Core.Tests;

/// <summary>Protocol 1.1 (docs/protocol/v1.md §3, §9; specs/002-web-board/contracts/protocol-1.1.md).</summary>
public class ProtocolTests
{
    private static JsonSchema Schema => ProtocolSchema.Message;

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
    public void Current_protocol_version_is_2_2() => Assert.Equal("2.2", Protocol.Version);

    /// <summary>012: an answer of the human in an agent's place names whom it replaces; the envelope schema knows it.</summary>
    [Fact]
    public void Schema_accepts_inPlaceOf_with_at_least_one_address()
    {
        var answer = CommentMessage("2.2");
        answer["type"] = "answer";
        answer["inPlaceOf"] = new JsonArray("architect@default");

        Assert.True(Valid(answer));
        answer["inPlaceOf"] = new JsonArray();
        Assert.False(Valid(answer));
    }

    /// <summary>007: a question may carry expiresAt (set by `team permit`); the envelope schema knows it.</summary>
    [Fact]
    public void Schema_accepts_expiresAt_on_a_1_2_question()
    {
        var question = CommentMessage("1.2");
        question["type"] = "question";
        question["expiresAt"] = "2026-12-18T10:30:00Z";

        Assert.True(Valid(question));
        question["expiresAt"] = 5; // `format` is an annotation in this evaluator: the type is what is checked
        Assert.False(Valid(question));
    }

    [Fact]
    public void Comment_type_serializes_as_comment()
    {
        Assert.Equal("\"comment\"", JsonSerializer.Serialize(MessageType.Comment, TeamJson.Options));
        Assert.Equal(MessageType.Comment, JsonSerializer.Deserialize<MessageType>("\"comment\"", TeamJson.Options));
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.1")]
    [InlineData("1.2")]
    [InlineData("2.0")]
    [InlineData("2.1")]
    [InlineData("2.2")]
    public void Schema_accepts_comment_messages_of_every_minor_version(string version) =>
        Assert.True(Valid(CommentMessage(version)));

    [Theory]
    [InlineData("2.3")]
    [InlineData("1.3")]
    [InlineData("1.10")]
    public void Schema_rejects_unknown_protocol_versions(string version) =>
        Assert.False(Valid(CommentMessage(version)));

    [Fact]
    public void New_messages_carry_the_current_version_and_stored_ones_keep_theirs()
    {
        var fresh = new Message("01JDQ4M8ZKX3V2R7T9N5B6C1HE", "p", "human", ["dev-1"], ["dev-1@default"], MessageType.Info,
            "t", null, Priority.Normal, "hi", [], null, DateTimeOffset.UnixEpoch);
        var old = fresh with { ProtocolVersion = "1.0" };

        Assert.Equal("2.2", fresh.ToDto().ProtocolVersion);
        Assert.Equal("1.0", old.ToDto().ProtocolVersion);
    }
}
