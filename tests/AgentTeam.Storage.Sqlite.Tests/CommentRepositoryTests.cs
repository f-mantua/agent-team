using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>Task comments on SQLite (data-model.md TaskComment, migration 0003).</summary>
public sealed class CommentRepositoryTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, 123, TimeSpan.Zero);
    private readonly TempDataDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Comments_persist_across_restart_in_order()
    {
        const string p = "01JDQ000000000000000000001";
        var task = new BoardTask("01JDQ000000000000000000020", p, 1, "Login", "", TaskState.Doing, null, "dev-1", "default",
            "human", [], [], null, null, 1, T0, T0);
        var first = new TaskComment(p, "01JDQ000000000000000000031", task.Id, "human", "cover <empty> ISBN — àccénts",
            "01JDQ000000000000000000041", T0);
        var second = new TaskComment(p, "01JDQ000000000000000000032", task.Id, "dev-1", "done", null, T0.AddTicks(1));

        await using (var store = new SqliteTeamStore(_dir.Path))
        {
            await store.WriteAsync(async s =>
            {
                await s.Projects.InsertAsync(new Project(p, "alpha", null, BoardProvider.Local, new Dictionary<string, string>(), T0));
                await s.Teams.InsertAsync(new Team(p, "default", null, T0));
                await s.Tasks.InsertAsync(task);
                await s.Comments.InsertAsync(second);
                await s.Comments.InsertAsync(first);
                return 0;
            });
        }

        await using var reopened = new SqliteTeamStore(_dir.Path);
        var list = await reopened.ReadAsync(s => s.Comments.ListAsync(p, task.Id));
        Assert.Equal([first, second], list);
    }
}
