using AgentTeam.Cli;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// QA (T-15): `team wait --until-message` on the real stack: it outlasts several long-polls without exiting, rides out a
/// server that is down when it starts and one that restarts while it waits, and exits 0 with the message.
/// </summary>
public class WaitUntilMessageScenarioTests
{
    [Fact]
    public async Task It_outlasts_several_polls_and_a_server_restart_then_exits_0_with_the_message()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));

        var output = new StringWriter();
        var error = new StringWriter();
        // Polls of 1 s: the 5 s below are several polls that come back empty.
        var env = h.Env(dir) with { MaxWaitPerCall = TimeSpan.FromSeconds(1), PollInterval = TimeSpan.FromMilliseconds(200), Out = output, Error = error };
        var wait = CliApp.RunAsync(["--as", "tester", "wait", "--until-message"], env);

        await Task.Delay(5000);
        Assert.False(wait.IsCompleted, $"exited early: {error}");

        await h.StopServerAsync();
        await Task.Delay(3000);
        Assert.False(wait.IsCompleted, $"exited while the server was down: {error}");
        await h.StartServerAsync();

        var sent = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "tester", "wake up")).Json<MessageDto>();
        var exit = await wait.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(exit == 0, error.ToString());
        Assert.Contains(sent.Id, output.ToString(), StringComparison.Ordinal);
        Assert.Contains("wake up", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task It_starts_while_the_server_is_down_and_gets_the_message_once_it_is_back()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));
        await h.StopServerAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var env = h.Env(dir) with { MaxWaitPerCall = TimeSpan.FromSeconds(1), PollInterval = TimeSpan.FromMilliseconds(200), Out = output, Error = error };
        var wait = CliApp.RunAsync(["--as", "tester", "wait", "--until-message"], env);

        await Task.Delay(3000);
        Assert.False(wait.IsCompleted, $"exited because the server was down at start: {error}");
        await h.StartServerAsync();
        var sent = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "tester", "back")).Json<MessageDto>();
        var exit = await wait.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(exit == 0, error.ToString());
        Assert.Contains(sent.Id, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_project_it_authenticates_once_the_server_is_back()
    {
        // pr-t15 review 2: retries also while authenticating (--project needs the server to resolve the name).
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));
        await h.StopServerAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        using var probe = new RetryProbe();
        var env = h.Env(dir) with
        {
            HttpHandler = probe, MaxWaitPerCall = TimeSpan.FromSeconds(1),
            PollInterval = TimeSpan.FromMilliseconds(200), Out = output, Error = error,
        };
        var wait = CliApp.RunAsync(["--as", "tester", "--project", "shop", "wait", "--until-message"], env);

        // T-29: observe a real retry before restarting, regardless of how long the first connection took.
        await Task.WhenAny(wait, probe.Retried.Task).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(wait.IsCompleted, $"exited while authenticating against a server that was down: {error}");
        await h.StartServerAsync();
        var sent = (await h.TeamAsync(dir, "--as", "dev-1", "--json", "send", "tester", "auth later")).Json<MessageDto>();

        Assert.True(await wait.WaitAsync(TimeSpan.FromSeconds(30)) == 0, error.ToString());
        Assert.Contains(sent.Id, output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_gone_past_the_limit_ends_the_wait_with_exit_20()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("shop");
        await h.InitProjectAsync(dir, "shop", ("dev-1", "dev"), ("tester", "tester"));

        var error = new StringWriter();
        var env = h.Env(dir) with
        {
            MaxWaitPerCall = TimeSpan.FromSeconds(1), PollInterval = TimeSpan.FromMilliseconds(200),
            ServerGoneLimit = TimeSpan.FromSeconds(2), Out = new StringWriter(), Error = error,
        };
        var wait = CliApp.RunAsync(["--as", "tester", "wait", "--until-message"], env);
        await Task.Delay(1500);
        await h.StopServerAsync();

        var exit = await wait.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(20, exit);
        Assert.Contains("server_unreachable", error.ToString(), StringComparison.Ordinal);
    }

    private sealed class RetryProbe() : DelegatingHandler(new SocketsHttpHandler { UseProxy = false })
    {
        private int attempts;
        public TaskCompletionSource Retried { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref attempts) == 2)
            {
                Retried.TrySetResult();
            }
            return base.SendAsync(request, cancellationToken);
        }
    }
}
