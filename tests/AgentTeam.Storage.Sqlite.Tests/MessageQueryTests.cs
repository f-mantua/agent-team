using System.Diagnostics;
using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;

namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>
/// The feed query on SQLite at board scale (FR-026, SC-007). Filter semantics are covered, for SQLite and in
/// memory alike, by the shared store contract suite.
/// </summary>
public sealed class MessageQueryTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
    private const string P = "01JDQ000000000000000000001";
    private readonly TempDataDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task A_page_of_10000_messages_is_read_in_under_200_ms()
    {
        await using var store = new SqliteTeamStore(_dir.Path);
        string[] agents = ["dev-1", "dev-2", "tester", "lead", "human"];
        await store.WriteAsync(async s =>
        {
            await s.Projects.InsertAsync(new Project(P, "big", null, BoardProvider.Local, new Dictionary<string, string>(), T0));
            for (var i = 0; i < 10_000; i++)
            {
                var from = agents[i % agents.Length];
                var to = agents[(i + 1) % agents.Length];
                var refs = i % 50 == 0 ? new List<MessageRef> { new(RefKind.Task, $"T-{i % 500}", null, null) } : [];
                await s.Messages.InsertAsync(new Message($"01JDQ{i:D21}", P, from == "human" ? from : from + "@default", [to], [to],
                    i % 7 == 0 ? MessageType.Bug : MessageType.Info, $"thread-{i % 100}", null, Priority.Normal, $"message {i}",
                    refs, null, T0.AddSeconds(i)));
            }
            return 0;
        });

        MessageFilter[] filters =
        [
            new(),
            new(Agent: "tester", AgentAddress: "tester@default"),
            new(Thread: "thread-42"),
            new(Type: MessageType.Bug),
            new(TaskRefs: ["T-100"], TaskThread: "task-T-100"),
            new(Before: "01JDQ000000000000000005000", Limit: 200),
        ];
        await store.ReadAsync(s => s.Messages.QueryAsync(P, new MessageFilter())); // warm-up

        foreach (var filter in filters)
        {
            var watch = Stopwatch.StartNew();
            var page = await store.ReadAsync(s => s.Messages.QueryAsync(P, filter));
            watch.Stop();

            Assert.NotEmpty(page);
            Assert.True(watch.ElapsedMilliseconds < 200, $"{filter} took {watch.ElapsedMilliseconds} ms");
        }
        var first = await store.ReadAsync(s => s.Messages.QueryAsync(P, new MessageFilter(Limit: 200)));
        Assert.Equal(200, first.Count);
        Assert.Equal("message 9999", first[0].Body);
    }
}
