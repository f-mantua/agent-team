using System.Threading.Channels;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Runner;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>006 T016/T017: runner rows and pending permission questions read from the runner files (data-model.md).</summary>
public sealed class RunnerWatcherTests : IDisposable
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    const string TwoAgents = """
        {"version":1,"agents":[
          {"name":"be-dev","role":"dev","cli":"claude","permissionTimeoutMinutes":20},
          {"name":"fe-dev","role":"dev","cli":"claude"}]}
        """;

    readonly TempDirs dirs = new();
    readonly FakeTimeProvider time = new(T0);
    readonly List<FileLock> locks = [];

    public void Dispose()
    {
        locks.ForEach(l => l.Dispose());
        dirs.Dispose();
    }

    KnownProject Project(string id, string? folder = null, string agents = TwoAgents)
    {
        folder ??= dirs.NewDir("folder-" + id);
        Directory.CreateDirectory(Path.Combine(folder, ProjectConfig.DirectoryName));
        File.WriteAllText(AgentsFile.PathIn(folder), agents);
        return new KnownProject(id, "name-" + id, folder, "http://127.0.0.1:5199", T0);
    }

    RunnerFiles Runner(string pid, string agent, RunnerStatus status, bool live, Action<RunnerFiles>? more = null)
    {
        var files = RunnerFiles.For(dirs.DataDir, pid, agent);
        files.EnsureDirectory();
        files.WriteState(new RunnerState
        {
            Agent = agent, ProjectId = pid, Cli = "claude", Pid = 1, State = status, Since = T0.AddMinutes(-3),
            SessionId = "5f0c2f4e-0000-4000-8000-000000000001", SessionCreated = true,
            PendingMessages = ["m1", "m2"],
            LastTurn = new LastTurn { StartedAt = T0.AddMinutes(-5), EndedAt = T0.AddMinutes(-4), Outcome = TurnOutcome.Ok, CostUsd = 0.12m },
        });
        if (live)
        {
            locks.Add(files.TryLockRunner()!);
        }
        more?.Invoke(files);
        return files;
    }

    RunnerWatcher Watcher() => new(dirs.DataDir, time);

    [Fact]
    public void Rows_follow_agents_json_and_an_agent_without_a_runner_folder_is_stopped()
    {
        var p = Project("p1");
        Runner("p1", "be-dev", RunnerStatus.Waiting, live: true);

        var rows = Watcher().Poll([p]).Runners["p1"];

        Assert.Equal(["be-dev", "fe-dev"], rows.Select(r => r.Agent));
        Assert.Equal(DisplayState.Waiting, rows[0].Status.Display);
        Assert.Equal(DisplayState.Stopped, rows[1].Status.Display);
        Assert.Null(rows[1].Since);
        Assert.False(rows[1].HasSession);
    }

    [Fact]
    public void A_row_carries_since_last_turn_queued_and_session_like_team_runners()
    {
        var p = Project("p1");
        Runner("p1", "be-dev", RunnerStatus.Waiting, live: true);

        var row = Watcher().Poll([p]).Runners["p1"][0];

        Assert.Equal(T0.AddMinutes(-3), row.Since);
        Assert.Equal(TurnOutcome.Ok, row.LastTurn!.Outcome);
        Assert.Equal(0.12m, row.LastTurn.CostUsd);
        Assert.Equal(2, row.Queued);
        Assert.True(row.HasSession);
        Assert.Equal("waiting", row.Status.Label);
    }

    [Fact]
    public void A_runner_that_died_shows_stopped_runner_gone_as_in_team_runners()
    {
        var p = Project("p1");
        Runner("p1", "be-dev", RunnerStatus.Running, live: false);

        var row = Watcher().Poll([p]).Runners["p1"][0];

        Assert.Equal(DisplayState.RunnerGone, row.Status.Display);
        Assert.Equal("stopped (runner gone)", row.Status.Label);
    }

    [Fact]
    public void A_runner_folder_not_in_agents_json_is_listed_after_the_others()
    {
        var p = Project("p1");
        Runner("p1", "old-dev", RunnerStatus.Stopped, live: false);

        Assert.Equal(["be-dev", "fe-dev", "old-dev"], Watcher().Poll([p]).Runners["p1"].Select(r => r.Agent));
    }

    [Fact]
    public void Without_a_readable_agents_json_the_runner_folders_are_still_listed()
    {
        var p = Project("p1", agents: "{ not json");
        Runner("p1", "be-dev", RunnerStatus.Waiting, live: true);

        Assert.Equal(["be-dev"], Watcher().Poll([p]).Runners["p1"].Select(r => r.Agent));
    }

    [Fact]
    public void Pending_questions_come_from_live_runners_with_expiry_from_the_agents_timeout_oldest_first_across_projects()
    {
        var p1 = Project("p1");
        var p2 = Project("p2");
        Runner("p1", "be-dev", RunnerStatus.Running, live: true,
            f => f.WritePermission(new PendingPermission("q-late", "Bash", T0.AddMinutes(-1))));
        Runner("p2", "fe-dev", RunnerStatus.Running, live: true,
            f => f.WritePermission(new PendingPermission("q-early", "Edit", T0.AddMinutes(-2))));
        // A dead runner's leftover question is not pending.
        Runner("p2", "be-dev", RunnerStatus.Running, live: false,
            f => f.WritePermission(new PendingPermission("q-dead", "Bash", T0.AddMinutes(-9))));

        var questions = Watcher().Poll([p1, p2]).Questions;

        Assert.Equal(["q-early", "q-late"], questions.Select(q => q.QuestionId));
        var late = questions[1];
        Assert.Equal(("p1", "be-dev", "Bash"), (late.ProjectId, late.Agent, late.Tool));
        Assert.Equal(T0.AddMinutes(-1), late.Since);
        Assert.Equal(T0.AddMinutes(19), late.ExpiresAt); // be-dev: permissionTimeoutMinutes 20
        Assert.Equal(T0.AddMinutes(13), questions[0].ExpiresAt); // fe-dev: default 15
        Assert.Null(late.Request);
    }

    [Fact]
    public void An_expired_question_is_not_pending()
    {
        var p = Project("p1");
        Runner("p1", "be-dev", RunnerStatus.Running, live: true,
            f => f.WritePermission(new PendingPermission("q1", "Bash", T0, Expired: ["q1"])));

        Assert.Empty(Watcher().Poll([p]).Questions);
    }

    [Fact]
    public void A_question_no_longer_named_disappears_at_the_next_poll()
    {
        var p = Project("p1");
        var files = Runner("p1", "be-dev", RunnerStatus.Running, live: true,
            f => f.WritePermission(new PendingPermission("q1", "Bash", T0)));
        var watcher = Watcher();
        Assert.Single(watcher.Poll([p]).Questions);

        files.ClearPermission();

        Assert.Empty(watcher.Poll([p]).Questions);
    }

    [Fact]
    public async Task It_polls_at_once_then_every_500_ms_of_the_injected_clock()
    {
        var p = Project("p1");
        var results = Channel.CreateUnbounded<RunnerWatcher.WatchResult>();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var run = Watcher().RunAsync(() => [p], r => results.Writer.TryWrite(r), cts.Token);

        await results.Reader.ReadAsync(cts.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), cts.Token);
        Runner("p1", "be-dev", RunnerStatus.Waiting, live: true);
        time.Advance(TimeSpan.FromMilliseconds(499));
        Assert.False(results.Reader.TryRead(out _));
        time.Advance(TimeSpan.FromMilliseconds(1));
        var second = await results.Reader.ReadAsync(cts.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), cts.Token);

        Assert.Equal(DisplayState.Waiting, second.Runners["p1"][0].Status.Display);
        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void The_model_takes_rows_and_questions_and_keeps_a_fetched_request()
    {
        var p = Project("p1");
        Runner("p1", "be-dev", RunnerStatus.Running, live: true,
            f => f.WritePermission(new PendingPermission("q1", "Bash", T0)));
        var model = new ConsoleModel();
        model.SetProjects([p]);
        var watcher = Watcher();

        model.Apply(watcher.Poll([p]));
        model.SetRequest("q1", "run dotnet test");
        model.Apply(watcher.Poll([p]));

        Assert.Equal(["be-dev", "fe-dev"], model.Projects[0].Snapshot.Runners.Select(r => r.Agent));
        Assert.Equal("run dotnet test", Assert.Single(model.Questions).Request);
    }
}
