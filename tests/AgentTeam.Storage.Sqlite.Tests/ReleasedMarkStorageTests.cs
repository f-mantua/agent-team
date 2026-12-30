using System.Globalization;
using AgentTeam.Contracts;
using AgentTeam.Core;
using AgentTeam.Core.Domain;
using AgentTeam.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>
/// The mark Released in the database, also when an older server uses the same database in between. The older server is
/// represented by the statements it runs (SqliteTaskRepository before migration 0008): keep them as they are.
/// </summary>
public sealed class ReleasedMarkStorageTests : IDisposable
{
    private readonly TempDataDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));

    public void Dispose() => _dir.Dispose();

    /// <summary>A project whose tasks T-1 and T-2 are in done and released.</summary>
    private async Task<(string ProjectId, string HumanToken)> SeedAsync()
    {
        await using var store = new SqliteTeamStore(_dir.Path);
        var core = new TeamCore(store, _time);
        var init = await core.Projects.InitAsync(new InitProjectRequest { Name = "shop", RootPath = "/tmp/shop" });
        var human = await core.Agents.ResolveAsync(init.Project.Id, init.HumanToken);
        foreach (var number in new[] { 1, 2 })
        {
            await core.Tasks.CreateAsync(human, new CreateTaskRequest { Title = "Task " + number });
            foreach (var to in new[] { TaskState.Doing, TaskState.Review, TaskState.Done })
            {
                await core.Tasks.UpdateStatusAsync(human, "T-" + number, new UpdateTaskStatusRequest { Status = to });
            }
            await store.MarkReleasedAsync(init.Project.Id, number, _time.GetUtcNow());
        }
        return (init.Project.Id, init.HumanToken);
    }

    private async Task<IReadOnlyList<TaskDto>> ListAsync(string projectId, string humanToken)
    {
        await using var store = new SqliteTeamStore(_dir.Path);
        var core = new TeamCore(store, _time);
        return await core.Tasks.ListAsync(await core.Agents.ResolveAsync(projectId, humanToken));
    }

    private void Exec(string sql, params (string Name, object Value)[] parameters)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }
        cmd.ExecuteNonQuery();
    }

    private List<string> Strings(string sql)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read())
        {
            rows.Add(r.GetString(0));
        }
        return rows;
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection($"Data Source={_dir.DatabasePath};Foreign Keys=True;Pooling=False");
        c.Open();
        return c;
    }

    private string NowAsStored() =>
        _time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>What an older server does to move a task: the update of the row and the history entry.</summary>
    private void OlderServerMoves(string projectId, int number, string from, string to)
    {
        _time.Advance(TimeSpan.FromMinutes(1));
        (string, object)[] values =
        [
            ("$p", projectId), ("$n", number), ("$from", from), ("$to", to), ("$at", NowAsStored()),
        ];
        Exec("""
            UPDATE tasks SET number = $n, title = title, description = description, status = $to,
                status_before_blocked = NULL, assignee = assignee, team = team, created_by = created_by,
                refs = refs, external_id = external_id, external_url = external_url, version = version + 1,
                created_at = created_at, updated_at = $at
            WHERE project_id = $p AND number = $n
            """, values);
        Exec("""
            INSERT INTO task_history (project_id, task_id, at, actor, from_status, to_status, assignee, reason)
            SELECT project_id, id, $at, 'human', $from, $to, assignee, NULL FROM tasks WHERE project_id = $p AND number = $n
            """, values);
    }

    [Fact]
    public async Task The_mark_is_stored_and_read_back()
    {
        var (project, token) = await SeedAsync();

        Assert.All(await ListAsync(project, token), t => Assert.Equal(_time.GetUtcNow(), t.ReleasedAt));
    }

    [Fact]
    public async Task Tasks_of_a_database_from_before_the_mark_are_kept_without_it()
    {
        var (project, token) = await SeedAsync();
        // As the version before the mark left it.
        Exec("ALTER TABLE tasks DROP COLUMN released_at; DELETE FROM schema_migrations WHERE version = 8;");

        var tasks = await ListAsync(project, token);

        Assert.Equal([("T-1", TaskState.Done, null), ("T-2", TaskState.Done, (DateTimeOffset?)null)],
            tasks.Select(t => (t.Number, t.Status, t.ReleasedAt)));
    }

    [Fact]
    public async Task An_older_server_reads_released_tasks_as_done_and_can_add_tasks()
    {
        var (project, token) = await SeedAsync();

        Exec("""
            INSERT INTO tasks (project_id, id, number, title, description, status, status_before_blocked, assignee, team, created_by,
                refs, external_id, external_url, version, created_at, updated_at)
            VALUES ($p, '01JDQ000000000000000000030', 3, 'Task 3', '', 'todo', NULL, NULL, 'default', 'human', '[]', NULL, NULL, 1, $at, $at)
            """, ("$p", project), ("$at", NowAsStored()));

        Assert.Equal(["done", "done", "todo"], Strings("""
            SELECT status FROM (SELECT project_id, id, number, title, description, status, status_before_blocked, assignee, team,
                created_by, refs, external_id, external_url, version, created_at, updated_at FROM tasks) ORDER BY number
            """));
        Assert.Null((await ListAsync(project, token))[2].ReleasedAt);
    }

    [Fact]
    public async Task A_task_an_older_server_reopened_and_finished_is_not_released_any_more()
    {
        var (project, token) = await SeedAsync();
        var releasedAt = _time.GetUtcNow();

        OlderServerMoves(project, 1, "done", "todo");
        OlderServerMoves(project, 1, "todo", "doing");
        OlderServerMoves(project, 1, "doing", "review");
        OlderServerMoves(project, 1, "review", "done");

        // The column still has the old time: only the rule can tell that it is outdated.
        Assert.Equal(2, Strings("SELECT released_at FROM tasks WHERE released_at IS NOT NULL").Count);
        Assert.Equal([("T-1", TaskState.Done, null), ("T-2", TaskState.Done, (DateTimeOffset?)releasedAt)],
            (await ListAsync(project, token)).Select(t => (t.Number, t.Status, t.ReleasedAt)));
    }
}
