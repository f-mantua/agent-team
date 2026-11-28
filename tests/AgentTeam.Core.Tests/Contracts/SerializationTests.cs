using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using Json.Schema;

namespace AgentTeam.Core.Tests.Contracts;

public class SerializationTests
{
    private static MessageDto SampleMessage() => new()
    {
        Id = "01JDQ4M8ZKX3V2R7T9N5B6C1HE",
        ProjectId = "01JDQ3Y0A1B2C3D4E5F6G7H8J9",
        From = "dev-1@default",
        To = ["tester"],
        Recipients = ["tester@default"],
        Type = MessageType.Handoff,
        Thread = "login",
        Priority = Priority.Normal,
        Body = "Login pronto",
        Refs = [new RefDto { Kind = RefKind.Branch, Value = "feat/login", Pushed = true }],
        CreatedAt = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero),
        Receipt = new ReceiptDto { DeliveredAt = null, AckedAt = null },
    };

    [Fact]
    public void Serializes_camelCase_and_enums_as_lowercase_strings()
    {
        var json = JsonSerializer.Serialize(SampleMessage(), TeamJson.Options);
        var node = JsonNode.Parse(json)!.AsObject();

        Assert.Equal("handoff", node["type"]!.GetValue<string>());
        Assert.Equal("normal", node["priority"]!.GetValue<string>());
        Assert.Equal("branch", node["refs"]![0]!["kind"]!.GetValue<string>());
        Assert.Equal("1.0", node["protocolVersion"]!.GetValue<string>());
        Assert.False(node.ContainsKey("replyTo"), "i null non vanno serializzati");
        Assert.False(node.ContainsKey("Type"));
    }

    [Fact]
    public void Round_trips_a_message()
    {
        var original = SampleMessage();
        var json = JsonSerializer.Serialize(original, TeamJson.Options);
        var back = JsonSerializer.Deserialize<MessageDto>(json, TeamJson.Options)!;

        Assert.Equal(original.Id, back.Id);
        Assert.Equal(MessageType.Handoff, back.Type);
        Assert.Equal("feat/login", back.Refs[0].Value);
        Assert.True(back.Refs[0].Pushed);
        Assert.Equal(original.CreatedAt, back.CreatedAt);
    }

    [Fact]
    public void Deserializes_multiword_enum_values_case_insensitively()
    {
        var dto = JsonSerializer.Deserialize<SetStatusRequest>("""{"status":"busy"}""", TeamJson.Options)!;
        Assert.Equal(AgentStatus.Busy, dto.Status);
    }

    [Fact]
    public void Serialized_message_validates_against_protocol_schema()
    {
        var schema = JsonSchema.FromFile(Path.Combine(AppContext.BaseDirectory, "message.schema.json"));
        var json = JsonSerializer.Serialize(SampleMessage(), TeamJson.Options);

        var result = schema.Evaluate(JsonDocument.Parse(json).RootElement,
            new EvaluationOptions { OutputFormat = OutputFormat.List });

        Assert.True(result.IsValid, JsonSerializer.Serialize(result));
    }
}
