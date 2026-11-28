using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

internal sealed class SqliteTeamRepository(SqliteDb db) : ITeamRepository
{
    private const string Columns = "project_id, name, lead_agent, created_at";

    public Task InsertAsync(Team team) =>
        db.ExecuteAsync($"INSERT INTO teams ({Columns}) VALUES ($p, $name, $lead, $created)", Params(team));

    public Task UpdateAsync(Team team) =>
        db.ExecuteAsync("UPDATE teams SET lead_agent = $lead, created_at = $created WHERE project_id = $p AND name = $name",
            Params(team));

    public Task<Team?> GetAsync(string projectId, string name) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM teams WHERE project_id = $p AND name = $name", Map,
            ("$p", projectId), ("$name", name));

    public async Task<IReadOnlyList<Team>> ListAsync(string projectId) =>
        await db.QueryAsync($"SELECT {Columns} FROM teams WHERE project_id = $p ORDER BY name", Map, ("$p", projectId));

    private static (string, object?)[] Params(Team t) =>
        [("$p", t.ProjectId), ("$name", t.Name), ("$lead", t.Lead), ("$created", Date(t.CreatedAt))];

    private static Team Map(SqliteDataReader r) =>
        new(r.Str("project_id"), r.Str("name"), r.StrOrNull("lead_agent"), r.Date("created_at"));
}
