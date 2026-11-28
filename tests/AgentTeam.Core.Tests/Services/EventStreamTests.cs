using AgentTeam.Contracts;
using AgentTeam.Core.Services;

namespace AgentTeam.Core.Tests.Services;

public class EventStreamTests
{
    private static async Task<List<EventDto>> CollectAsync(IAsyncEnumerable<EventDto> stream, int count)
    {
        var list = new List<EventDto>();
        await foreach (var e in stream)
        {
            list.Add(e);
            if (list.Count == count)
            {
                break;
            }
        }
        return list;
    }

    [Fact]
    public async Task Stream_filters_by_thread_and_type_and_includes_the_message()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var after = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000))[^1].Id;
        var stream = t.Core.Events.StreamAsync(new EventFilter(t.ProjectId, Thread: "login"), after, cts.Token);
        var collect = CollectAsync(stream, 2);

        await t.SendAsync("dev-1", "tester", "a", thread: "other");
        var m1 = (await t.SendAsync("dev-1", "tester", "b", MessageType.Handoff, thread: "login")).Message;
        var m2 = (await t.SendAsync("tester", "dev-1", "c", MessageType.Bug, thread: "login")).Message;

        var got = await collect;
        Assert.Equal([m1.Id, m2.Id], got.Select(e => e.Message!.Id));
        Assert.All(got, e => Assert.Equal(EventKinds.MessageSent, e.Kind));
    }

    [Fact]
    public async Task Stream_filters_by_agent_and_type()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"), ("dev-2", "dev", "default"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var after = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000))[^1].Id;
        var collect = CollectAsync(t.Core.Events.StreamAsync(new EventFilter(t.ProjectId, Agent: "tester", Type: "bug"), after, cts.Token), 1);

        await t.SendAsync("dev-1", "dev-2", "non per tester", MessageType.Bug);
        await t.SendAsync("dev-1", "tester", "info per tester");
        var bug = (await t.SendAsync("dev-2", "tester", "bug per tester", MessageType.Bug)).Message;

        Assert.Equal(bug.Id, Assert.Single(await collect).Message!.Id);
    }

    [Fact]
    public async Task Stream_replays_after_last_event_id_then_goes_live_without_duplicates()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        var cursor = (await t.Core.Events.ListAsync(t.ProjectId, null, 1000))[^1].Id;
        var past = (await t.SendAsync("dev-1", "tester", "passato")).Message;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var collect = CollectAsync(t.Core.Events.StreamAsync(new EventFilter(t.ProjectId, Type: "info"), cursor, cts.Token), 2);
        await Task.Delay(50);
        var live = (await t.SendAsync("dev-1", "tester", "live")).Message;

        var got = await collect;
        Assert.Equal([past.Id, live.Id], got.Select(e => e.Message!.Id));
    }

    [Fact]
    public async Task Stream_never_crosses_projects()
    {
        var t = await Team1.CreateAsync(("dev-1", "dev", "default"), ("tester", "tester", "default"));
        var other = await t.H.InitProjectAsync("other");
        var cursor = (await t.Core.Events.ListAsync(other.Project.Id, null, 100))[^1].Id;
        using var cts = new CancellationTokenSource();
        var seen = new List<EventDto>();
        var reader = Task.Run(async () =>
        {
            try
            {
                await foreach (var e in t.Core.Events.StreamAsync(new EventFilter(other.Project.Id), cursor, cts.Token))
                {
                    seen.Add(e);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        await Task.Delay(50);
        await t.SendAsync("dev-1", "tester");
        await Task.Delay(200);
        await cts.CancelAsync();
        await reader;

        Assert.Empty(seen);
    }
}
