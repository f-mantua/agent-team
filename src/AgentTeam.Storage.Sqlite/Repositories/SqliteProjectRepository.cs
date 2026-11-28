using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

internal sealed class SqliteProjectRepository(SqliteDb db) : IProjectRepository
{
    private const string Columns = "id, name, root_path, board_provider, board_settings, created_at";

    public Task InsertAsync(Project project) =>
        db.ExecuteAsync($"INSERT INTO projects ({Columns}) VALUES ($id, $name, $root, $provider, $settings, $created)",
            Params(project));

    public Task UpdateAsync(Project project) =>
        db.ExecuteAsync("""
            UPDATE projects SET name = $name, root_path = $root, board_provider = $provider,
                board_settings = $settings, created_at = $created
            WHERE id = $id
            """, Params(project));

    public Task<Project?> GetAsync(string projectId) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM projects WHERE id = $id", Map, ("$id", projectId));

    // The name column is COLLATE NOCASE: comparison is case-insensitive.
    public Task<Project?> FindByNameAsync(string name) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM projects WHERE name = $name", Map, ("$name", name));

    public async Task<IReadOnlyList<Project>> ListAsync() =>
        await db.QueryAsync($"SELECT {Columns} FROM projects ORDER BY id", Map);

    private static (string, object?)[] Params(Project p) =>
    [
        ("$id", p.Id), ("$name", p.Name), ("$root", p.RootPath), ("$provider", Enum(p.BoardProvider)),
        ("$settings", Json(p.BoardSettings)), ("$created", Date(p.CreatedAt)),
    ];

    private static Project Map(SqliteDataReader r) => new(
        r.Str("id"), r.Str("name"), r.StrOrNull("root_path"), r.Enum<BoardProvider>("board_provider"),
        r.Json<Dictionary<string, string>>("board_settings"), r.Date("created_at"));
}
