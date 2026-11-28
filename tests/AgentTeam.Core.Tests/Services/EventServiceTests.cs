using AgentTeam.Contracts;

namespace AgentTeam.Core.Tests.Services;

public class EventServiceTests
{
    [Fact]
    public async Task Init_records_project_initialized_and_events_list_in_order_with_cursor()
    {
        var h = new CoreHarness();
        var init = await h.InitProjectAsync();
        var pid = init.Project.Id;

        var events = await h.Core.Events.ListAsync(pid, after: null, limit: 100);
        var first = Assert.Single(events, e => e.Kind == EventKinds.ProjectInitialized);
        Assert.Equal("human", first.Actor);
        Assert.Equal(pid, first.SubjectId);

        var after = await h.Core.Events.ListAsync(pid, after: events[^1].Id, limit: 100);
        Assert.Empty(after);
    }

    [Fact]
    public async Task Published_events_reach_subscribers()
    {
        var h = new CoreHarness();
        var seen = new List<EventDto>();
        using var sub = h.Core.EventStream.Subscribe(null, e => seen.Add(e));

        await h.InitProjectAsync();

        Assert.Contains(seen, e => e.Kind == EventKinds.ProjectInitialized);
    }
}
