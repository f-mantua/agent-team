using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Data.Sqlite;
using static AgentTeam.Storage.Sqlite.SqliteValues;

namespace AgentTeam.Storage.Sqlite.Repositories;

/// <summary>Contracts, immutable versions and subscriptions.</summary>
internal sealed class SqliteContractRepository(SqliteDb db) : IContractRepository
{
    private const string Columns = "project_id, name, owner, description, latest_version, created_at";

    public Task InsertAsync(Contract contract) =>
        db.ExecuteAsync($"INSERT INTO contracts ({Columns}) VALUES ($p, $name, $owner, $description, $latest, $created)",
            Params(contract));

    public Task UpdateAsync(Contract contract) =>
        db.ExecuteAsync("""
            UPDATE contracts SET owner = $owner, description = $description, latest_version = $latest, created_at = $created
            WHERE project_id = $p AND name = $name
            """, Params(contract));

    public Task<Contract?> GetAsync(string projectId, string name) =>
        db.FirstOrDefaultAsync($"SELECT {Columns} FROM contracts WHERE project_id = $p AND name = $name", Map,
            ("$p", projectId), ("$name", name));

    public async Task<IReadOnlyList<Contract>> ListAsync(string projectId) =>
        await db.QueryAsync($"SELECT {Columns} FROM contracts WHERE project_id = $p ORDER BY name", Map, ("$p", projectId));

    public Task InsertVersionAsync(ContractVersion version) =>
        db.ExecuteAsync("""
            INSERT INTO contract_versions (project_id, name, version, content, summary, published_by, published_at)
            VALUES ($p, $name, $version, $content, $summary, $by, $at)
            """,
            ("$p", version.ProjectId), ("$name", version.Name), ("$version", version.Version), ("$content", version.Content),
            ("$summary", version.Summary), ("$by", version.PublishedBy), ("$at", Date(version.PublishedAt)));

    public Task<ContractVersion?> GetVersionAsync(string projectId, string name, int version) =>
        db.FirstOrDefaultAsync("""
            SELECT project_id, name, version, content, summary, published_by, published_at FROM contract_versions
            WHERE project_id = $p AND name = $name AND version = $version
            """, r => new ContractVersion(r.Str("project_id"), r.Str("name"), r.Int("version"), r.Str("content"),
                r.StrOrNull("summary"), r.Str("published_by"), r.Date("published_at")),
            ("$p", projectId), ("$name", name), ("$version", version));

    // Idempotent subscription: a second subscription keeps the original date.
    public Task SubscribeAsync(string projectId, string name, string agent, DateTimeOffset at) =>
        db.ExecuteAsync("""
            INSERT OR IGNORE INTO contract_subscriptions (project_id, name, agent, subscribed_at)
            VALUES ($p, $name, $agent, $at)
            """, ("$p", projectId), ("$name", name), ("$agent", agent), ("$at", Date(at)));

    public Task UnsubscribeAsync(string projectId, string name, string agent) =>
        db.ExecuteAsync("DELETE FROM contract_subscriptions WHERE project_id = $p AND name = $name AND agent = $agent",
            ("$p", projectId), ("$name", name), ("$agent", agent));

    public async Task<IReadOnlyList<string>> ListSubscribersAsync(string projectId, string name) =>
        await db.QueryAsync("""
            SELECT agent FROM contract_subscriptions
            WHERE project_id = $p AND name = $name
            ORDER BY agent
            """, r => r.Str("agent"), ("$p", projectId), ("$name", name));

    private static (string, object?)[] Params(Contract c) =>
    [
        ("$p", c.ProjectId), ("$name", c.Name), ("$owner", c.Owner), ("$description", c.Description),
        ("$latest", c.LatestVersion), ("$created", Date(c.CreatedAt)),
    ];

    private static Contract Map(SqliteDataReader r) => new(
        r.Str("project_id"), r.Str("name"), r.Str("owner"), r.StrOrNull("description"), r.Int("latest_version"),
        r.Date("created_at"));
}
