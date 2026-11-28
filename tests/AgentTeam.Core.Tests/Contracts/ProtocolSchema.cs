using Json.Schema;

namespace AgentTeam.Core.Tests.Contracts;

/// <summary>docs/protocol/message.schema.json, loaded once (the schema registry rejects a second registration of its $id).</summary>
public static class ProtocolSchema
{
    private static readonly Lazy<JsonSchema> Lazy =
        new(() => JsonSchema.FromFile(Path.Combine(AppContext.BaseDirectory, "message.schema.json")));

    public static JsonSchema Message => Lazy.Value;
}
