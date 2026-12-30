namespace AgentTeam.Board.Tests;

/// <summary>Exercise the shipped ES modules in isolation. No project, real timers or API requests are needed.</summary>
public sealed class ProjectLifecycleTests(BoardFixture board) : IClassFixture<BoardFixture>
{
    async Task<string[]> RunAsync(string scenario)
    {
        var page = await board.NewPageAsync();
        await page.GotoAsync(board.PageUrl("test"));
        return await page.EvaluateAsync<string[]>("async () => {" + Harness + scenario + "}");
    }

    const string Harness = """
        const { createRefresh } = await import('/board/assets/refresh.js');
        const { createProjectLifecycle } = await import('/board/assets/project.js');
        const log = [];
        const pending = new Map();
        let registered;
        const timerReady = new Promise(resolve => { registered = resolve; });
        const register = (fn, delay) => { pending.set(fn, delay); registered(); return fn; };
        const cancel = fn => pending.delete(fn);
        const timers = { setTimeout: register, setInterval: register, clearTimeout: cancel, clearInterval: cancel };
        let now = 0;
        const clock = { now: () => now };
        let release;
        const held = new Promise(resolve => { release = resolve; });
        function project(read = async id => ({ project: { id } })) {
          return createProjectLifecycle({
            timers, clock, read, reset() {}, render: view => log.push(view.project.id),
            ready() {}, refreshRelated() {}, periodic() {}, onError() {},
            subscribe: () => ({ close: () => log.push('closed') }),
          });
        }
        """;

    [Fact]
    public async Task Concurrent_refreshes_share_one_request()
    {
        var events = await RunAsync("""
            const scheduler = createRefresh({ timers, clock, request: () => { log.push('read'); return held; } });
            const first = scheduler.refresh();
            const second = scheduler.refresh();
            release();
            await Promise.all([first, second]);
            return log;
            """);
        Assert.Equal(["read"], events);
    }

    [Fact]
    public async Task A_rejected_refresh_releases_the_next_request()
    {
        var events = await RunAsync("""
            const scheduler = createRefresh({ timers, clock, request: async () => {
              log.push('read');
              if (log.length === 1) throw Error('offline');
            } });
            await scheduler.refresh().catch(e => log.push(e.message));
            await scheduler.refresh();
            return log;
            """);
        Assert.Equal(["read", "offline", "read"], events);
    }

    [Fact]
    public async Task A_project_switch_ignores_the_previous_request_even_when_returning_to_the_same_id()
    {
        var events = await RunAsync("""
            let first = true;
            const projects = project(async id => {
              if (first) { first = false; await held; }
              return { project: { id } };
            });
            const old = projects.start('A');
            await projects.start('B');
            await projects.start('A');
            release();
            await old;
            return log;
            """);
        Assert.Equal(["B", "closed", "A"], events);
    }

    [Fact]
    public async Task A_refresh_finishing_after_a_switch_cannot_render_the_old_project()
    {
        var events = await RunAsync("""
            let reads = 0;
            const projects = project(async id => {
              if (++reads === 2) await held;
              return { project: { id } };
            });
            await projects.start('A');
            const refresh = projects.current.scheduler.refresh();
            await Promise.resolve();
            await projects.start('B');
            release();
            await refresh;
            return log;
            """);
        Assert.Equal(["A", "closed", "B"], events);
    }

    [Fact]
    public async Task Disposal_cancels_the_interval_and_the_throttled_refresh_and_closes_the_stream_once()
    {
        var events = await RunAsync("""
            const projects = project();
            await projects.start('A');
            now = 250;
            projects.schedule();
            projects.schedule();
            log.push([...pending.values()].join(','));
            projects.dispose();
            projects.dispose();
            log.push(String(pending.size));
            return log;
            """);
        Assert.Equal(["A", "5000,750", "closed", "0"], events);
    }

    [Fact]
    public async Task Disposing_during_initial_retry_cancels_the_timer_and_finishes_start()
    {
        var events = await RunAsync("""
            const projects = project(async () => { throw Error('offline'); });
            const start = projects.start('A');
            await timerReady;
            log.push(String(pending.size));
            projects.dispose();
            await start;
            log.push(String(pending.size));
            return log;
            """);
        Assert.Equal(["1", "0"], events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_late_answer_cannot_update_or_revoke_the_next_project(bool refused)
    {
        var events = await RunAsync("const refused = " + (refused ? "true;" : "false;") + """
            const projects = project();
            await projects.start('A');
            const answer = projects.answer(async () => { await held; if (refused) throw Error('revoked'); });
            await projects.start('B');
            release();
            if (await answer) log.push('applied');
            return log;
            """);
        Assert.Equal(["A", "closed", "B"], events);
    }
}
