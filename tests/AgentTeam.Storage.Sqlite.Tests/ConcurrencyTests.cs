using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>Atomic task claim (T099 on SQLite) and isolation between readers and the writer.</summary>
public sealed class ConcurrencyTests : IDisposable
{
    private const string P = "01JDQ000000000000000000001";
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private readonly TempDataDir _dir = new();
    private readonly SqliteTeamStore _store;

    public ConcurrencyTests() => _store = new SqliteTeamStore(_dir.Path);

    public void Dispose()
    {
        _store.Dispose();
        _dir.Dispose();
    }

    private static BoardTask FreeTask() =>
        new("01JDQ000000000000000000020", P, 1, "Title", "desc", TaskState.Todo, null, null, "default", "lead",
            [], [], null, null, 1, T0, T0);

    private async Task SeedAsync()
    {
        await _store.WriteAsync(async s =>
        {
            await s.Projects.InsertAsync(new Project(P, "alpha", null, BoardProvider.Local, new Dictionary<string, string>(), T0));
            await s.Teams.InsertAsync(new Team(P, "default", null, T0));
            await s.Tasks.InsertAsync(FreeTask());
            return 0;
        });
    }

    [Fact]
    public async Task Ten_parallel_claims_with_same_expected_version_have_one_winner()
    {
        await SeedAsync();
        var task = FreeTask();

        var results = await Task.WhenAll(Enumerable.Range(1, 10).Select(i => Task.Run(() => _store.WriteAsync(s =>
            s.Tasks.UpdateAsync(task with { Assignee = $"dev-{i}", Status = TaskState.Doing, Version = 2 }, expectedVersion: 1)))));

        Assert.Single(results, r => r);
        var got = (await _store.ReadAsync(s => s.Tasks.GetAsync(P, task.Id)))!;
        Assert.Equal(2, got.Version);
        Assert.Equal(TaskState.Doing, got.Status);
        Assert.NotNull(got.Assignee);
    }

    [Fact]
    public async Task Ten_parallel_read_then_claim_have_one_winner()
    {
        await SeedAsync();

        var winners = await Task.WhenAll(Enumerable.Range(1, 10).Select(i => Task.Run(() => _store.WriteAsync(async s =>
        {
            var current = (await s.Tasks.GetAsync(P, FreeTask().Id))!;
            if (current.Assignee is not null)
            {
                return null;
            }
            var ok = await s.Tasks.UpdateAsync(current with { Assignee = $"dev-{i}", Version = current.Version + 1 }, current.Version);
            return ok ? $"dev-{i}" : null;
        }))));

        var winner = Assert.Single(winners, w => w is not null);
        Assert.Equal(winner, (await _store.ReadAsync(s => s.Tasks.GetAsync(P, FreeTask().Id)))!.Assignee);
    }

    [Fact]
    public async Task Reads_run_while_a_write_is_pending_and_do_not_see_uncommitted_data()
    {
        await SeedAsync();
        var inserted = new TaskCompletionSource();
        var release = new TaskCompletionSource();

        var write = _store.WriteAsync(async s =>
        {
            await s.Teams.InsertAsync(new Team(P, "frontend", null, T0));
            inserted.SetResult();
            await release.Task;
            return 0;
        });
        await inserted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var teams = await _store.ReadAsync(s => s.Teams.ListAsync(P)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["default"], teams.Select(t => t.Name));

        release.SetResult();
        await write;
        Assert.Equal(2, (await _store.ReadAsync(s => s.Teams.ListAsync(P))).Count);
    }

    [Fact]
    public async Task Failed_write_does_not_block_the_next_one()
    {
        await SeedAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _store.WriteAsync<int>(_ => throw new InvalidOperationException("boom")));

        await _store.WriteAsync(async s => { await s.Teams.InsertAsync(new Team(P, "qa", null, T0)); return 0; });
        Assert.NotNull(await _store.ReadAsync(s => s.Teams.GetAsync(P, "qa")));
    }
}
