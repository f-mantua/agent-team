using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Runner;

internal static class UsageReader
{
    internal static long? Count(JsonElement value, string key) =>
        value.Prop(key) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt64(out var v) && v is >= 0 and <= int.MaxValue ? v : null;

    internal static UsageTokens? Read(JsonElement result, bool inclusive)
    {
        if (result.Prop("usage") is not { ValueKind: JsonValueKind.Object } usage) return null;
        var input = Count(usage, "input_tokens");
        var output = Count(usage, "output_tokens");
        var cached = Count(usage, inclusive ? "cached_input_tokens" : "cache_read_input_tokens");
        var writes = inclusive ? 0L : Count(usage, "cache_creation_input_tokens");
        if (inclusive && cached > input) return null;
        return new(inclusive ? input - cached : input, cached, writes, output,
            inclusive ? input + output : input + cached + writes + output);
    }
}
