using System.Net.Http.Json;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>007 T020 (contracts/rest-api.md "Runner log", data-model.md RunnerLogLine / RunnerTurn).</summary>
public class RunnerLogEndpointTests
{
    private static readonly DateTimeOffset Life = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    /// <summary>The app is disposed by the test (`await using var _ = s.App`); disposing the setup itself does nothing.</summary>
    private sealed record Setup(TestApp App, string Pid, HttpClient Human, HttpClient Dev1, HttpClient Dev2, string BoardToken) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static async Task<Setup> StartAsync()
    {
        var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var (dev1, _) = await app.JoinAsync(init.Project.Id, "dev-1");
        var (dev2, _) = await app.JoinAsync(init.Project.Id, "dev-2");
        var human = app.ClientWithToken(init.HumanToken);
        var access = await (await human.PostAsync(Api.P(Routes.BoardAccess, init.Project.Id), null)).ReadAsync<BoardAccessDto>();
        return new Setup(app, init.Project.Id, human, dev1, dev2, access.Token);
    }

    private static string Log(string pid, string agent) => Api.P(Routes.RunnerLog, pid, ("name", agent));

    private static string Turns(string pid, string agent) => Api.P(Routes.RunnerTurns, pid, ("name", agent));

    private static RunnerLogLineDto Line(string text, int? turn = 1, RunnerLogKind kind = RunnerLogKind.Cli) =>
        new() { At = Life.AddSeconds(1), Turn = turn, Kind = kind, Text = text };

    private static RunnerLogUploadRequest Upload(IReadOnlyList<RunnerLogLineDto>? lines = null, IReadOnlyList<RunnerTurnDto>? turns = null,
        int gap = 0) =>
        new() { RunnerStartedAt = Life, Lines = lines ?? [], Turns = turns ?? [], Gap = gap };

    private static RunnerTurnDto Turn(int n, string? outcome = null) => new()
    {
        Turn = n,
        StartedAt = Life.AddMinutes(n),
        EndedAt = outcome is null ? null : Life.AddMinutes(n).AddSeconds(30),
        Outcome = outcome,
        ExitCode = outcome is null ? null : 0,
        CostUsd = outcome is null ? null : 0.05m,
    };

    [Fact]
    public async Task The_agent_uploads_lines_and_turns_and_the_human_reads_them_back()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;

        var res = await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload(
            [Line("turn 1 started (1 message)", 1, RunnerLogKind.Runner), Line("Bash: dotnet build")], [Turn(1)]));

        Assert.Equal(202, (int)res.StatusCode);
        Assert.Equal(2, (await res.ReadAsync<RunnerLogUploadResponse>()).LastSeq);
        var log = await (await s.Human.GetAsync(Log(s.Pid, "dev-1"))).ReadAsync<RunnerLogDto>();
        Assert.True(log.HasRunner);
        Assert.Equal([1L, 2L], log.Lines.Select(l => l.Seq));
        Assert.Equal(["turn 1 started (1 message)", "Bash: dotnet build"], log.Lines.Select(l => l.Text));
        Assert.Equal([RunnerLogKind.Runner, RunnerLogKind.Cli], log.Lines.Select(l => l.Kind));
        Assert.Equal(Life.AddSeconds(1), log.Lines[0].At);
        var turns = await (await s.Human.GetAsync(Turns(s.Pid, "dev-1"))).ReadAsync<RunnerTurnsDto>();
        var turn = Assert.Single(turns.Turns);
        Assert.Equal(1, turn.Turn);
        Assert.Equal(Life, turn.RunnerStartedAt);
        Assert.Null(turn.EndedAt);

        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line("done")], [Turn(1, "ok")]));
        var ended = Assert.Single((await (await s.Human.GetAsync(Turns(s.Pid, "dev-1"))).ReadAsync<RunnerTurnsDto>()).Turns);
        Assert.Equal("ok", ended.Outcome);
        Assert.Equal(0.05m, ended.CostUsd);
        Assert.NotNull(ended.EndedAt);
    }

    [Fact]
    public async Task Only_the_agent_itself_uploads()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;
        var body = Upload([Line("x")]);

        await HttpAssert.ErrorAsync(await s.Dev2.PostJsonAsync(Log(s.Pid, "dev-1"), body), 403, ErrorCodes.Forbidden);
        await HttpAssert.ErrorAsync(await s.Human.PostJsonAsync(Log(s.Pid, "dev-1"), body), 403, ErrorCodes.Forbidden);
        var board = s.App.ClientWithToken(s.BoardToken);
        await HttpAssert.ErrorAsync(await board.PostJsonAsync(Log(s.Pid, "dev-1"), body), 401, ErrorCodes.Unauthorized);

        Assert.False((await (await s.Human.GetAsync(Log(s.Pid, "dev-1"))).ReadAsync<RunnerLogDto>()).HasRunner);
    }

    /// <summary>pr-reviewer 007 (4): the human is not an agent with a runner: not even under its own name.</summary>
    [Fact]
    public async Task The_human_never_uploads_not_even_under_its_own_name()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;

        await HttpAssert.ErrorAsync(await s.Human.PostJsonAsync(Log(s.Pid, "human"), Upload([Line("x")])), 403, ErrorCodes.Forbidden);
        Assert.False((await (await s.Human.GetAsync(Log(s.Pid, "human"))).ReadAsync<RunnerLogDto>()).HasRunner);
    }

    [Fact]
    public async Task More_than_200_lines_a_call_is_refused_and_a_long_text_is_cut_at_4000()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;

        var tooMany = await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([.. Enumerable.Range(0, 201).Select(i => Line($"l{i}"))]));
        var exactly = await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([.. Enumerable.Range(0, 200).Select(i => Line($"l{i}"))]));
        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line(new string('x', 5000)), Line(new string('y', 4000))]));

        await HttpAssert.ErrorAsync(tooMany, 400, ErrorCodes.ValidationError);
        Assert.Equal(202, (int)exactly.StatusCode);
        var lines = (await (await s.Human.GetAsync(Log(s.Pid, "dev-1") + "?after=200")).ReadAsync<RunnerLogDto>()).Lines;
        Assert.Equal(4000, lines[0].Text.Length);
        Assert.EndsWith("…[cut]", lines[0].Text, StringComparison.Ordinal);
        Assert.Equal(new string('y', 4000), lines[1].Text);
    }

    [Fact]
    public async Task A_gap_becomes_a_gap_line_before_the_batch_and_a_gap_kind_in_lines_is_refused()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;

        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line("after the gap")], gap: 37));
        var refused = await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line("fake gap", null, RunnerLogKind.Gap)]));
        var negative = await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload(gap: -1));

        var lines = (await (await s.Human.GetAsync(Log(s.Pid, "dev-1"))).ReadAsync<RunnerLogDto>()).Lines;
        Assert.Equal([RunnerLogKind.Gap, RunnerLogKind.Cli], lines.Select(l => l.Kind));
        Assert.Contains("37 lines dropped", lines[0].Text, StringComparison.Ordinal);
        await HttpAssert.ErrorAsync(refused, 400, ErrorCodes.ValidationError);
        await HttpAssert.ErrorAsync(negative, 400, ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Only_the_newest_2000_lines_and_50_turns_are_kept()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;
        for (var batch = 0; batch < 11; batch++)
        {
            var res = await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"),
                Upload([.. Enumerable.Range(0, 200).Select(i => Line($"b{batch}-{i}"))]));
            Assert.Equal(202, (int)res.StatusCode);
        }
        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload(turns: [.. Enumerable.Range(1, 50).Select(n => Turn(n, "ok"))]));
        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload(turns: [.. Enumerable.Range(51, 10).Select(n => Turn(n, "ok"))]));

        var all = await (await s.Human.GetAsync(Log(s.Pid, "dev-1") + "?limit=2000")).ReadAsync<RunnerLogDto>();
        var turns = (await (await s.Human.GetAsync(Turns(s.Pid, "dev-1"))).ReadAsync<RunnerTurnsDto>()).Turns;

        Assert.Equal(2000, all.Lines.Count);
        Assert.Equal(201L, all.Lines[0].Seq);
        Assert.Equal(2200L, all.Lines[^1].Seq);
        Assert.Equal(50, turns.Count);
        Assert.Equal(60, turns[0].Turn);
        Assert.Equal(11, turns[^1].Turn);
        await HttpAssert.ErrorAsync(
            await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload(turns: [.. Enumerable.Range(1, 51).Select(n => Turn(n))])), 400, ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Reading_takes_after_and_limit_and_refuses_values_out_of_range()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;
        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([.. Enumerable.Range(1, 10).Select(i => Line($"l{i}"))]));

        var page = await (await s.Human.GetAsync(Log(s.Pid, "dev-1") + "?after=3&limit=4")).ReadAsync<RunnerLogDto>();

        Assert.Equal([4L, 5L, 6L, 7L], page.Lines.Select(l => l.Seq));
        Assert.Empty((await (await s.Human.GetAsync(Log(s.Pid, "dev-1") + "?after=10")).ReadAsync<RunnerLogDto>()).Lines);
        foreach (var bad in new[] { "?limit=0", "?limit=2001", "?after=-1" })
        {
            await HttpAssert.ErrorAsync(await s.Human.GetAsync(Log(s.Pid, "dev-1") + bad), 400, ErrorCodes.ValidationError);
        }
    }

    [Fact]
    public async Task Who_may_read_a_runner_log()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;
        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line("x")], [Turn(1)]));
        var board = s.App.ClientWithToken(s.BoardToken);

        foreach (var url in new[] { Log(s.Pid, "dev-1"), Turns(s.Pid, "dev-1") })
        {
            Assert.Equal(200, (int)(await s.Human.GetAsync(url)).StatusCode);
            Assert.Equal(200, (int)(await board.GetAsync(url)).StatusCode);
            Assert.Equal(200, (int)(await s.Dev1.GetAsync(url)).StatusCode);
            await HttpAssert.ErrorAsync(await s.Dev2.GetAsync(url), 403, ErrorCodes.Forbidden);
        }
        await HttpAssert.ErrorAsync(await s.Human.GetAsync(Log(s.Pid, "ghost")), 404, ErrorCodes.AgentNotFound);
        await HttpAssert.ErrorAsync(await s.Human.GetAsync(Turns(s.Pid, "ghost")), 404, ErrorCodes.AgentNotFound);
    }

    [Fact]
    public async Task An_agent_that_never_uploaded_has_no_runner()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;

        var log = await (await s.Human.GetAsync(Log(s.Pid, "dev-2"))).ReadAsync<RunnerLogDto>();

        Assert.False(log.HasRunner);
        Assert.Empty(log.Lines);
        Assert.Empty((await (await s.Human.GetAsync(Turns(s.Pid, "dev-2"))).ReadAsync<RunnerTurnsDto>()).Turns);
    }

    // ---------- transient events ----------

    private static async Task<List<EventDto>> ReadEventsAsync(HttpClient client, string url, Func<Task> act, int expectedRunner, TimeSpan wait)
    {
        using var cts = new CancellationTokenSource(wait);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken));
        var found = new List<EventDto>();
        var pending = reader.ReadLineAsync(cts.Token).AsTask();
        // The stream is subscribed once the replay of the stored events has been read: wait for the first stored event.
        Assert.StartsWith("id: ", (await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken))!, StringComparison.Ordinal);
        await act();
        try
        {
            while (expectedRunner == 0 || found.Count(e => e.Kind is EventKinds.RunnerLog or EventKinds.RunnerTurn) < expectedRunner)
            {
                var line = await reader.ReadLineAsync(cts.Token);
                if (line is null)
                {
                    break;
                }
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                {
                    found.Add(JsonSerializer.Deserialize<EventDto>(line[6..], TeamJson.Options)!);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // No more events in time: what came is the answer.
        }
        return found;
    }

    [Fact]
    public async Task With_include_runner_the_stream_gets_runner_log_and_runner_turn_with_the_agents_data()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;
        var url = Api.P(Routes.EventsStream, s.Pid) + "?include=runner&agent=dev-1";

        var events = await ReadEventsAsync(s.Human, url,
            async () => await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line("hello"), Line("world")], [Turn(1)])),
            expectedRunner: 2, wait: TimeSpan.FromSeconds(10));

        var runner = events.Where(e => e.Kind is EventKinds.RunnerLog or EventKinds.RunnerTurn).ToList();
        var log = Assert.Single(runner, e => e.Kind == EventKinds.RunnerLog);
        Assert.Equal("dev-1", log.Data!["agent"]!.GetValue<string>());
        var lines = log.Data["lines"]!.AsArray();
        Assert.Equal(["hello", "world"], lines.Select(l => l!["text"]!.GetValue<string>()));
        Assert.Equal([1L, 2L], lines.Select(l => l!["seq"]!.GetValue<long>()));
        var turn = Assert.Single(runner, e => e.Kind == EventKinds.RunnerTurn);
        Assert.Equal("dev-1", turn.Data!["agent"]!.GetValue<string>());
        Assert.Equal(1, turn.Data["turn"]!["turn"]!.GetValue<int>());
    }

    [Fact]
    public async Task Without_include_runner_or_for_another_agent_no_runner_event_arrives()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;

        foreach (var url in new[]
        {
            Api.P(Routes.EventsStream, s.Pid),
            Api.P(Routes.EventsStream, s.Pid) + "?include=runner&agent=dev-2",
        })
        {
            var events = await ReadEventsAsync(s.Human, url,
                async () => await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line("hello")], [Turn(1)])),
                expectedRunner: 0, wait: TimeSpan.FromSeconds(1.5));

            Assert.DoesNotContain(events, e => e.Kind is EventKinds.RunnerLog or EventKinds.RunnerTurn);
        }
    }

    [Fact]
    public async Task Runner_events_are_not_stored_and_an_agent_cannot_ask_for_them()
    {
        await using var s = await StartAsync();
        await using var _ = s.App;
        await s.Dev1.PostJsonAsync(Log(s.Pid, "dev-1"), Upload([Line("hello")], [Turn(1)]));

        var stored = await s.Human.GetFromJsonAsync<List<EventDto>>(Api.P(Routes.Events, s.Pid) + "?limit=1000", TeamJson.Options);
        var asked = await s.Dev2.GetAsync(Api.P(Routes.EventsStream, s.Pid) + "?include=runner");

        Assert.DoesNotContain(stored!, e => e.Kind is EventKinds.RunnerLog or EventKinds.RunnerTurn);
        await HttpAssert.ErrorAsync(asked, 403, ErrorCodes.HumanOnly);
    }
}
