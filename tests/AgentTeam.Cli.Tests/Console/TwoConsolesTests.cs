using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Tests.Console;

/// <summary>
/// 006 T061 (FR-005, SC-004): two consoles on the same machine. An answer sent from one makes the question vanish from
/// the other within 2 s (both follow the runner's permission.json, which the runner clears once it has the answer), and
/// the other console's own answer is then refused as no longer pending.
/// </summary>
public sealed class TwoConsolesTests : IAsyncLifetime
{
    static readonly DateTimeOffset T0 = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    CliHarness h = null!;
    KnownProject project = null!;

    public async ValueTask InitializeAsync()
    {
        h = await CliHarness.StartAsync();
        var pid = await h.SetupProjectAsync();
        await h.JoinAsync("be-dev");
        project = new KnownProject(pid, "shop", h.Dirs.Project, "http://127.0.0.1:5199", T0);
    }

    public async ValueTask DisposeAsync() => await h.DisposeAsync();

    [Fact]
    public async Task An_answer_in_one_console_removes_the_question_from_the_other_within_two_seconds()
    {
        var ct = TestContext.Current.CancellationToken;
        var ask = await h.RunAsync("--as", "be-dev", "send", "human", "Bash: dotnet test", "--type", "question", "--json");
        var id = ask.Json<MessageDto>().Id;
        // A live runner of be-dev (state.json and its lock) waiting on this question, as the watcher expects.
        File.WriteAllText(AgentsFile.PathIn(h.Dirs.Project), """{"version":1,"agents":[{"name":"be-dev","role":"dev","cli":"claude"}]}""");
        var files = RunnerFiles.For(h.Dirs.DataDir, project.ProjectId, "be-dev");
        files.EnsureDirectory();
        files.WriteState(new RunnerState
        {
            Agent = "be-dev", ProjectId = project.ProjectId, Cli = "claude", Pid = 1, State = RunnerStatus.Running,
            Since = DateTimeOffset.UtcNow, SessionId = "5f0c2f4e-0000-4000-8000-000000000001", SessionCreated = true,
        });
        using var runnerLock = files.TryLockRunner();
        files.WritePermission(new PendingPermission(id, "Bash", DateTimeOffset.UtcNow, null));
        var first = new ConsoleModel();
        var second = new ConsoleModel();
        first.SetProjects([project]);
        second.SetProjects([project]);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate = new Lock();
        Task Follow(ConsoleModel model) => new RunnerWatcher(h.Dirs.DataDir).RunAsync(() => [project], result =>
        {
            lock (gate)
            {
                model.Apply(result);
            }
        }, stop.Token);
        var watchers = new[] { Task.Run(() => Follow(first), ct), Task.Run(() => Follow(second), ct) };
        await Until(() => Count(first, gate) == 1 && Count(second, gate) == 1);

        var answered = await new ConsoleActions(h.Environment()).AnswerAsync(project, first.Questions[0], yes: true, ct);
        Assert.True(answered.Ok, answered.Text);
        var cleared = DateTime.UtcNow;
        files.ClearPermission(); // the runner got the answer and moved on

        await Until(() => Count(first, gate) == 0 && Count(second, gate) == 0);
        Assert.True(DateTime.UtcNow - cleared < TimeSpan.FromSeconds(2), "both consoles drop the question within 2 s");
        var late = await new ConsoleActions(h.Environment()).AnswerAsync(project,
            new PendingQuestion(project.ProjectId, "be-dev", id, "Bash", null, T0, T0.AddMinutes(15)), yes: false, ct);
        Assert.False(late.Ok);
        Assert.Contains("no longer pending", late.Text, StringComparison.Ordinal);

        await stop.CancelAsync();
        await Task.WhenAll(watchers).WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    static int Count(ConsoleModel model, Lock gate)
    {
        lock (gate)
        {
            return model.Questions.Count;
        }
    }

    static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            await Task.Delay(20);
        }
    }
}
