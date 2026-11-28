using System.Globalization;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Storage.Sqlite;

/// <summary>Conversions between domain values and SQLite columns (ISO-8601 UTC text, camelCase enums, JSON).</summary>
internal static class SqliteValues
{
    // Fixed width (7 decimals, 'Z'): exact round-trip, and lexicographic order = chronological order.
    private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";

    public static string Date(DateTimeOffset value) =>
        value.UtcDateTime.ToString(DateFormat, CultureInfo.InvariantCulture);

    public static object DateOrNull(DateTimeOffset? value) => value is { } v ? Date(v) : DBNull.Value;

    public static DateTimeOffset ParseDate(string text) =>
        DateTimeOffset.ParseExact(text, DateFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    public static string Enum<T>(T value) where T : struct, System.Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    public static object EnumOrNull<T>(T? value) where T : struct, System.Enum =>
        value is { } v ? Enum(v) : DBNull.Value;

    public static T ParseEnum<T>(string text) where T : struct, System.Enum =>
        System.Enum.Parse<T>(text, ignoreCase: true);

    public static string Json<T>(T value) => JsonSerializer.Serialize(value, TeamJson.Options);

    public static T ParseJson<T>(string text) =>
        JsonSerializer.Deserialize<T>(text, TeamJson.Options)
            ?? throw new InvalidDataException($"Unexpected null JSON value for {typeof(T).Name}.");

    public static object OrNull(string? value) => value is null ? DBNull.Value : value;
}
