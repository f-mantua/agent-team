using Microsoft.Data.Sqlite;

namespace AgentTeam.Storage.Sqlite;

/// <summary>Connessione e transazione di una sessione, con piccoli helper ADO.NET per i repository.</summary>
internal sealed class SqliteDb(SqliteConnection connection, SqliteTransaction transaction)
{
    public async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var cmd = Command(sql, parameters);
        return await cmd.ExecuteNonQueryAsync();
    }

    public async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var cmd = Command(sql, parameters);
        return await cmd.ExecuteScalarAsync();
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        await using var cmd = Command(sql, parameters);
        await using var reader = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await reader.ReadAsync())
        {
            list.Add(map(reader));
        }
        return list;
    }

    public async Task<T?> FirstOrDefaultAsync<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
        where T : class =>
        (await QueryAsync(sql, map, parameters)).FirstOrDefault();

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }
        return cmd;
    }
}

/// <summary>Lettura delle colonne per nome.</summary>
internal static class SqliteReaderExtensions
{
    public static string Str(this SqliteDataReader r, string column) => r.GetString(r.GetOrdinal(column));

    public static string? StrOrNull(this SqliteDataReader r, string column)
    {
        var i = r.GetOrdinal(column);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    public static int Int(this SqliteDataReader r, string column) => r.GetInt32(r.GetOrdinal(column));

    public static DateTimeOffset Date(this SqliteDataReader r, string column) => SqliteValues.ParseDate(r.Str(column));

    public static DateTimeOffset? DateOrNull(this SqliteDataReader r, string column) =>
        r.StrOrNull(column) is { } s ? SqliteValues.ParseDate(s) : null;

    public static T Enum<T>(this SqliteDataReader r, string column) where T : struct, System.Enum =>
        SqliteValues.ParseEnum<T>(r.Str(column));

    public static T? EnumOrNull<T>(this SqliteDataReader r, string column) where T : struct, System.Enum =>
        r.StrOrNull(column) is { } s ? SqliteValues.ParseEnum<T>(s) : null;

    public static T Json<T>(this SqliteDataReader r, string column) => SqliteValues.ParseJson<T>(r.Str(column));
}
