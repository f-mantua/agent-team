using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>
/// Project isolation at the SQLite repository level (T087, SC-009): two projects with identical
/// team, agent, contract and thread names and task numbers; every read and write on A neither
/// sees nor modifies B.
/// </summary>
public sealed class IsolationTests : IDisposable
{
    private const string A = "01JDQ00000000000000000000A";
    private const string B = "01JDQ00000000000000000000B";
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private readonly TempDataDir _dir = new();
    private readonly SqliteTeamStore _store;

    public IsolationTests() => _store = new SqliteTeamStore(_dir.Path);

    public void Dispose()
    {
        _store.Dispose();
        _dir.Dispose();
    }

    // Same "logical" ids in both projects: the keys include project_id.
    private const string MsgId = "01JDQ000000000000000000010";
    private const string TaskId = "01JDQ000000000000000000020";
    private const string ResId = "01JDQ000000000000000000030";
    private const string EvId = "01JDQ000000000000000000040";

    private async Task SeedAsync()
    {
        await _store.WriteAsync(async s =>
        {
            foreach (var (p, name) in new[] { (A, "alpha"), (B, "beta") })
            {
                await s.Projects.InsertAsync(new Project(p, name, null, BoardProvider.Local, new Dictionary<string, string>(), T0));
                await s.Teams.InsertAsync(new Team(p, "default", "lead-" + name, T0));
                await s.Agents.InsertAsync(new Agent(p, "dev-1", "default", "dev", CliKind.Copilot, "tok-" + name,
                    AgentStatus.Idle, T0, T0, null));
                await s.Messages.InsertAsync(new Message(MsgId, p, "human", ["dev-1"], ["dev-1"], MessageType.Info, "t",
                    null, Priority.Normal, "body-" + name, [], "k", T0));
                await s.Tasks.InsertAsync(new BoardTask(TaskId, p, 1, "task-" + name, "", TaskState.Todo, null, null,
                    "default", "human", [], [], null, null, 1, T0, T0));
                await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(p, TaskId, T0, "human", null, TaskState.Todo, null, name));
                await s.Contracts.InsertAsync(new Contract(p, "auth-lib", "dev-1", name, 1, T0));
                await s.Contracts.InsertVersionAsync(new ContractVersion(p, "auth-lib", 1, "content-" + name, null, "dev-1", T0));
                await s.Contracts.SubscribeAsync(p, "auth-lib", "dev-1", T0);
                await s.Reservations.InsertAsync(new FileReservation(ResId, p, "dev-1", ["src/**"], name, T0.AddHours(1), null, T0));
                await s.Events.InsertAsync(new TeamEvent(EvId, p, T0, "human", EventKinds.AgentJoined, "dev-1", null));
            }
            return 0;
        });
    }

    [Fact]
    public async Task Same_keys_in_two_projects_are_distinct_rows()
    {
        await SeedAsync();

        await _store.ReadAsync(async s =>
        {
            Assert.Equal("lead-alpha", (await s.Teams.GetAsync(A, "default"))!.Lead);
            Assert.Equal("lead-beta", (await s.Teams.GetAsync(B, "default"))!.Lead);
            Assert.Equal("body-alpha", (await s.Messages.GetAsync(A, MsgId))!.Body);
            Assert.Equal("body-beta", (await s.Messages.GetAsync(B, MsgId))!.Body);
            Assert.Equal("task-alpha", (await s.Tasks.GetByNumberAsync(A, 1))!.Title);
            Assert.Equal("task-beta", (await s.Tasks.GetAsync(B, TaskId))!.Title);
            Assert.Equal("alpha", Assert.Single(await s.Tasks.ListHistoryAsync(A, TaskId)).Reason);
            Assert.Equal("content-beta", (await s.Contracts.GetVersionAsync(B, "auth-lib", 1))!.Content);
            Assert.Equal("alpha", (await s.Reservations.GetAsync(A, ResId))!.Reason);
            Assert.Equal(A, Assert.Single(await s.Events.ListAsync(A, null, 10)).ProjectId);
            Assert.Single(await s.Agents.ListAsync(A));
            Assert.Single(await s.Tasks.ListAsync(A, new TaskFilter()));
            Assert.Single(await s.Messages.ListThreadAsync(A, "t"));
            Assert.Single(await s.Messages.ListForRecipientAsync(A, "dev-1", unackedOnly: false));
            Assert.Single(await s.Contracts.ListSubscribersAsync(A, "auth-lib"));
            Assert.Single(await s.Reservations.ListActiveAsync(A, T0));
            Assert.Equal(2, await s.Tasks.NextNumberAsync(B));
            Assert.Equal("dev-1", (await s.Agents.FindByTokenHashAsync(B, "tok-beta"))!.Agent.Name);
            Assert.Null(await s.Agents.FindByTokenHashAsync(A, "tok-beta"));
            Assert.Equal(B, await s.Agents.FindProjectOfTokenAsync("tok-beta"));
            Assert.Equal(MsgId, (await s.Messages.FindByIdempotencyKeyAsync(B, "human", "k"))!.Id);
            return 0;
        });
    }

    [Fact]
    public async Task Writes_on_project_a_do_not_touch_project_b()
    {
        await SeedAsync();

        await _store.WriteAsync(async s =>
        {
            await s.Teams.UpdateAsync(new Team(A, "default", null, T0));
            var agent = (await s.Agents.GetAsync(A, "dev-1"))!;
            await s.Agents.UpdateAsync(agent with { ManualStatus = AgentStatus.Busy });
            await s.Messages.MarkDeliveredAsync(A, "dev-1", [MsgId], T0.AddSeconds(1));
            Assert.Equal([MsgId], await s.Messages.AckAsync(A, "dev-1", [MsgId], T0.AddSeconds(2)));
            var task = (await s.Tasks.GetAsync(A, TaskId))!;
            Assert.True(await s.Tasks.UpdateAsync(task with { Assignee = "dev-1", Version = 2, DependsOn = [TaskId] }, 1));
            await s.Contracts.UpdateAsync(new Contract(A, "auth-lib", "dev-1", "x", 2, T0));
            await s.Contracts.UnsubscribeAsync(A, "auth-lib", "dev-1");
            var res = (await s.Reservations.GetAsync(A, ResId))!;
            await s.Reservations.UpdateAsync(res with { ReleasedAt = T0 });
            return 0;
        });

        await _store.ReadAsync(async s =>
        {
            Assert.Equal("lead-beta", (await s.Teams.GetAsync(B, "default"))!.Lead);
            Assert.Equal(AgentStatus.Idle, (await s.Agents.GetAsync(B, "dev-1"))!.ManualStatus);
            Assert.Equal(1, await s.Messages.CountUnackedAsync(B, "dev-1"));
            Assert.Null(Assert.Single(await s.Messages.GetReceiptsAsync(B, MsgId)).DeliveredAt);
            var taskB = (await s.Tasks.GetAsync(B, TaskId))!;
            Assert.Null(taskB.Assignee);
            Assert.Equal(1, taskB.Version);
            Assert.Empty(taskB.DependsOn);
            Assert.Equal(1, (await s.Contracts.GetAsync(B, "auth-lib"))!.LatestVersion);
            Assert.Equal(["dev-1"], await s.Contracts.ListSubscribersAsync(B, "auth-lib"));
            Assert.Single(await s.Reservations.ListActiveAsync(B, T0));
            return 0;
        });
    }

    [Fact]
    public async Task Task_update_with_other_project_id_does_not_match()
    {
        await SeedAsync();
        var taskA = (await _store.ReadAsync(s => s.Tasks.GetAsync(A, TaskId)))!;

        // Same id but a different project, and the version already changed in B: no cross effect.
        Assert.True(await _store.WriteAsync(s => s.Tasks.UpdateAsync(taskA with { ProjectId = B, Title = "b2", Version = 2 }, 1)));
        Assert.False(await _store.WriteAsync(s => s.Tasks.UpdateAsync(taskA with { ProjectId = B, Title = "b3", Version = 3 }, 1)));
        Assert.Equal("task-alpha", (await _store.ReadAsync(s => s.Tasks.GetAsync(A, TaskId)))!.Title);
        Assert.Equal("b2", (await _store.ReadAsync(s => s.Tasks.GetAsync(B, TaskId)))!.Title);
    }
}
