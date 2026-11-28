using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>Chiudere e riaprire lo store sullo stesso file conserva tutti i dati (supporto a SC-003).</summary>
public sealed class PersistenceTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, 123, TimeSpan.Zero);
    private readonly TempDataDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Reopening_the_store_keeps_all_data()
    {
        const string p = "01JDQ000000000000000000001";
        var project = new Project(p, "alpha", "/src/alpha", BoardProvider.Github,
            new Dictionary<string, string> { ["owner"] = "fede", ["repo"] = "x" }, T0);
        var agent = new Agent(p, "dev-1", "default", "dev", CliKind.Claude, "hash-1", AgentStatus.Busy,
            T0.AddMinutes(3), T0, T0.AddMinutes(9));
        var msg = new Message("01JDQ000000000000000000010", p, "dev-1@default", ["tester", "@default"], ["tester"],
            MessageType.Bug, "login", null, Priority.Urgent, "corpo con àccenti",
            [new MessageRef(RefKind.Commit, "abc123", null, "nota")], "k1", T0.AddTicks(1));
        var task = new BoardTask("01JDQ000000000000000000020", p, 7, "Titolo", "desc", TaskState.Blocked, TaskState.Review,
            "dev-1", "default", "human", ["01JDQ000000000000000000021"], [new MessageRef(RefKind.Pr, "12", null, null)],
            "42", "https://example.test/42", 3, T0, T0.AddHours(1));
        var dep = task with { Id = "01JDQ000000000000000000021", Number = 6, DependsOn = [], Status = TaskState.Todo, StatusBeforeBlocked = null };
        var reservation = new FileReservation("01JDQ000000000000000000030", p, "dev-1", ["src/**", "docs/*.md"], "lavoro",
            T0.AddHours(2), null, T0);
        var ev = new TeamEvent("01JDQ000000000000000000040", p, T0, "dev-1", EventKinds.AgentJoined, "dev-1", """{"role":"dev"}""");

        await using (var store = new SqliteTeamStore(_dir.Path))
        {
            await store.WriteAsync(async s =>
            {
                await s.Projects.InsertAsync(project);
                await s.Teams.InsertAsync(new Team(p, "default", "dev-1", T0));
                await s.Agents.InsertAsync(agent);
                await s.Messages.InsertAsync(msg);
                await s.Messages.MarkDeliveredAsync(p, "tester", [msg.Id], T0.AddSeconds(1));
                await s.Messages.AckAsync(p, "tester", [msg.Id], T0.AddSeconds(2));
                await s.Tasks.InsertAsync(dep);
                await s.Tasks.InsertAsync(task);
                await s.Tasks.AddHistoryAsync(new TaskHistoryEntry(p, task.Id, T0, "human", TaskState.Review, TaskState.Blocked, "dev-1", "attesa"));
                await s.Contracts.InsertAsync(new Contract(p, "auth-lib", "dev-1", "Auth", 1, T0));
                await s.Contracts.InsertVersionAsync(new ContractVersion(p, "auth-lib", 1, "contenuto", "prima", "dev-1", T0));
                await s.Contracts.SubscribeAsync(p, "auth-lib", "tester", T0);
                await s.Reservations.InsertAsync(reservation);
                await s.Events.InsertAsync(ev);
                return 0;
            });
        }

        await using var reopened = new SqliteTeamStore(_dir.Path);
        await reopened.ReadAsync(async s =>
        {
            var gotProject = (await s.Projects.GetAsync(p))!;
            Assert.Equal(project with { BoardSettings = gotProject.BoardSettings }, gotProject);
            Assert.Equal(project.BoardSettings, gotProject.BoardSettings);
            Assert.Equal("dev-1", (await s.Teams.GetAsync(p, "default"))!.Lead);
            Assert.Equal(agent, await s.Agents.GetAsync(p, "dev-1"));

            var gotMsg = (await s.Messages.GetAsync(p, msg.Id))!;
            Assert.Equal(msg.ToRaw, gotMsg.ToRaw);
            Assert.Equal(msg.Recipients, gotMsg.Recipients);
            Assert.Equal(msg.Refs, gotMsg.Refs);
            Assert.Equal(msg with { ToRaw = gotMsg.ToRaw, Recipients = gotMsg.Recipients, Refs = gotMsg.Refs }, gotMsg);
            var receipt = Assert.Single(await s.Messages.GetReceiptsAsync(p, msg.Id));
            Assert.Equal(new Receipt(p, msg.Id, "tester", T0.AddSeconds(1), T0.AddSeconds(2)), receipt);

            var gotTask = (await s.Tasks.GetAsync(p, task.Id))!;
            Assert.Equal(task.DependsOn, gotTask.DependsOn);
            Assert.Equal(task.Refs, gotTask.Refs);
            Assert.Equal(task with { DependsOn = gotTask.DependsOn, Refs = gotTask.Refs }, gotTask);
            Assert.Equal("attesa", Assert.Single(await s.Tasks.ListHistoryAsync(p, task.Id)).Reason);
            Assert.Equal(8, await s.Tasks.NextNumberAsync(p));

            Assert.Equal("contenuto", (await s.Contracts.GetVersionAsync(p, "auth-lib", 1))!.Content);
            Assert.Equal(["tester"], await s.Contracts.ListSubscribersAsync(p, "auth-lib"));

            var gotReservation = Assert.Single(await s.Reservations.ListActiveAsync(p, T0.AddMinutes(1)));
            Assert.Equal(reservation.Patterns, gotReservation.Patterns);
            Assert.Equal(reservation with { Patterns = gotReservation.Patterns }, gotReservation);

            Assert.Equal(ev, Assert.Single(await s.Events.ListAsync(p, null, 10)));
            return 0;
        });
    }

    [Fact]
    public async Task Dates_round_trip_exactly_and_are_normalized_to_utc()
    {
        var local = new DateTimeOffset(2026, 11, 28, 12, 30, 15, TimeSpan.FromHours(2)).AddTicks(1234567);
        await using var store = new SqliteTeamStore(_dir.Path);
        await store.WriteAsync(async s =>
        {
            await s.Projects.InsertAsync(new Project("01JDQ000000000000000000001", "alpha", null, BoardProvider.Local,
                new Dictionary<string, string>(), local));
            return 0;
        });

        var got = (await store.ReadAsync(s => s.Projects.GetAsync("01JDQ000000000000000000001")))!;
        Assert.Equal(local, got.CreatedAt);
        Assert.Equal(local.UtcTicks, got.CreatedAt.UtcTicks);
        Assert.Equal(TimeSpan.Zero, got.CreatedAt.Offset);
        Assert.Null(got.RootPath);
    }

    [Fact]
    public async Task Disposing_the_store_releases_the_database_file()
    {
        var store = new SqliteTeamStore(_dir.Path);
        await store.ReadAsync(s => s.Projects.ListAsync());
        await store.DisposeAsync();

        // Su Windows un file ancora aperto non può essere cancellato; ovunque il -wal deve essere chiuso.
        File.Delete(_dir.DatabasePath);
        Assert.False(File.Exists(_dir.DatabasePath));
        Assert.False(File.Exists(_dir.DatabasePath + "-wal"));
    }

    [Fact]
    public async Task Using_a_disposed_store_throws()
    {
        var store = new SqliteTeamStore(_dir.Path);
        store.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.ReadAsync(s => s.Projects.ListAsync()));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.WriteAsync(s => s.Projects.ListAsync()));
    }
}
