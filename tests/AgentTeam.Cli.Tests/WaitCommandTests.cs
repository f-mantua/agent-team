using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Cli.Tests;

public class WaitCommandTests
{
    [Fact]
    public async Task Wait_returns_when_a_message_arrives_and_does_not_ack()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");

        var wait = h.RunAsync("--as", "tester", "wait", "--timeout", "30");
        await Task.Delay(200);
        Assert.False(wait.IsCompleted);
        await h.RunAsync("send", "tester", "Login ready", "--type", "handoff", "--thread", "login");
        var res = await wait.WaitAsync(TimeSpan.FromSeconds(10));
        var inbox = (await h.RunAsync("--as", "tester", "inbox", "--json")).Json<List<MessageDto>>();

        Assert.Equal(0, res.ExitCode);
        Assert.Contains("handoff", res.Out);
        Assert.Contains("Login ready", res.Out);
        Assert.Single(inbox);
    }

    [Fact]
    public async Task Wait_returns_pending_messages_immediately_as_json()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");
        await h.RunAsync("send", "tester", "already here");

        var messages = (await h.RunAsync("--as", "tester", "wait", "--json")).Json<List<MessageDto>>();

        Assert.Equal("already here", Assert.Single(messages).Body);
    }

    [Fact]
    public async Task Wait_repeats_long_polls_until_total_timeout_then_exits_10()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");
        var time = new FakeTimeProvider();
        var counter = new CountingHandler(h.Handler, time);
        var env = h.Environment() with { Time = time, HttpHandler = counter, MaxWaitPerCall = TimeSpan.FromSeconds(1) };

        var res = await Cli.RunAsync(env, ["--as", "tester", "wait", "--timeout", "2"]);

        Assert.Equal(10, res.ExitCode);
        Assert.StartsWith("error[wait_timeout]", res.Error);
        Assert.Equal(2, counter.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/inbox/wait", StringComparison.Ordinal)));
        Assert.All(counter.Requests, r => Assert.Contains("timeoutSeconds=1", r.RequestUri!.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Server_down_fails_at_once_with_server_unreachable()
    {
        using var dirs = new TempDirs();
        var port = ClosedPort();
        new ProjectConfig { ProjectId = "01PID", Name = "shop", Server = $"http://127.0.0.1:{port}" }.Save(dirs.Project);
        new CredentialStore(dirs.DataDir).Save("01PID", "tester", "tok", $"http://127.0.0.1:{port}");

        var watch = Stopwatch.StartNew();
        var res = await Cli.RunAsync(Cli.Offline(dirs), ["--as", "tester", "wait", "--timeout", "600"]);

        // Fails at once: not a retry like --until-message (2 min) nor the 600 s timeout (T-20: bound 10 s, was 3 s).
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"wait gave up after {watch.Elapsed} (timeout 600 s)");
        Assert.Equal(20, res.ExitCode);
        Assert.StartsWith("error[server_unreachable]", res.Error);
        Assert.Contains("team serve", res.Error);
    }

    [Theory]
    [InlineData("--until-message")]
    [InlineData("--forever")]
    public async Task Until_message_keeps_polling_without_exit_10_and_exits_0_when_one_arrives(string flag)
    {
        // T-15: each wake-up of an interactive agent is a model turn; a timeout must not wake it.
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");
        var counter = new CountingHandler(h.Handler);
        // A 1 s long-poll can come back in 0.99 s, which counts as 'returned at once' and waits PollInterval (1 s by
        // default): the cadence then doubles and 2.6 s hold only 2 polls (flaky, QA). A short PollInterval keeps 3.
        var env = h.Environment() with { HttpHandler = counter, MaxWaitPerCall = TimeSpan.FromSeconds(1), PollInterval = TimeSpan.FromMilliseconds(50) };

        var wait = Cli.RunAsync(env, ["--as", "tester", "wait", flag]);
        await Task.Delay(2600);
        Assert.False(wait.IsCompleted, "the wait ended without a message");
        await h.RunAsync("send", "tester", "finally", "--thread", "t");
        var res = await wait.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, res.ExitCode);
        Assert.Contains("finally", res.Out, StringComparison.Ordinal);
        Assert.True(counter.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/inbox/wait", StringComparison.Ordinal)) >= 3);
    }

    [Fact]
    public async Task Until_message_rides_out_a_server_that_comes_back()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");
        await h.RunAsync("send", "tester", "waiting for you");
        var env = h.Environment() with { HttpHandler = new FailingFirst(h.Handler, 3), PollInterval = TimeSpan.FromMilliseconds(50) };

        var res = await Cli.RunAsync(env, ["--as", "tester", "wait", "--until-message"]).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("waiting for you", res.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Until_message_fails_when_the_server_stays_gone_past_the_limit()
    {
        using var dirs = new TempDirs();
        var port = ClosedPort();
        new ProjectConfig { ProjectId = "01PID", Name = "shop", Server = $"http://127.0.0.1:{port}" }.Save(dirs.Project);
        new CredentialStore(dirs.DataDir).Save("01PID", "tester", "tok", $"http://127.0.0.1:{port}");
        var env = Cli.Offline(dirs) with { ServerGoneLimit = TimeSpan.FromSeconds(1), PollInterval = TimeSpan.FromMilliseconds(100) };

        var watch = Stopwatch.StartNew();
        var res = await Cli.RunAsync(env, ["--as", "tester", "wait", "--until-message"]).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1), $"gave up after {watch.Elapsed}");
        Assert.Equal(20, res.ExitCode);
        Assert.StartsWith("error[server_unreachable]", res.Error);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("client-timeout")]
    [InlineData("502")]
    [InlineData("503")]
    [InlineData("504")]
    public async Task Until_message_rides_out_transient_failures_also_while_authenticating(string failure)
    {
        // pr-t15 review 2: --project makes authentication itself talk to the server, so it falls in the window too.
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");
        await h.RunAsync("send", "tester", "waiting for you");
        var pid = ProjectConfig.Find(h.Dirs.Project)!.Value.Config.ProjectId;
        var env = h.Environment() with { HttpHandler = new FailingFirst(h.Handler, 3, failure), PollInterval = TimeSpan.FromMilliseconds(50) };

        var res = await Cli.RunAsync(env, ["--as", "tester", "--project", pid, "wait", "--until-message"]).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.Contains("waiting for you", res.Out, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Until_message_waits_the_poll_interval_after_an_empty_poll_that_returned_at_once()
    {
        // pr-t15 review 3: a server answering [] at once must not turn the wait into a busy loop.
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");
        await h.RunAsync("send", "tester", "at last");
        var env = h.Environment() with { HttpHandler = new EmptyFirst(h.Handler, 4), PollInterval = TimeSpan.FromMilliseconds(250) };

        var watch = Stopwatch.StartNew();
        var res = await Cli.RunAsync(env, ["--as", "tester", "wait", "--until-message"]).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.True(res.ExitCode == 0, res.Error);
        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(900), $"4 empty polls took only {watch.Elapsed}");
    }

    [Fact]
    public async Task The_wait_command_summary_mentions_until_message()
    {
        await using var h = await CliHarness.StartAsync();

        var help = await h.RunAsync("--help");

        var line = help.Out.Split('\n').Single(l => l.TrimStart().StartsWith("wait ", StringComparison.Ordinal));
        Assert.Contains("--until-message", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Until_message_with_a_timeout_is_a_validation_error()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("wait", "--until-message", "--timeout", "600");

        Assert.Equal(ErrorCatalog.ExitCode(ErrorCodes.ValidationError), res.ExitCode);
        Assert.Contains("--until-message", res.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wait_rejects_a_non_positive_timeout()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var res = await h.RunAsync("wait", "--timeout", "0");

        Assert.Equal(2, res.ExitCode);
    }

    [Theory]
    [InlineData(600.0, 60)]
    [InlineData(61.2, 60)]
    [InlineData(1.4, 1)]
    [InlineData(0.99, 1)]
    [InlineData(0.4, 0)]
    [InlineData(0.0, 0)]
    public void Next_poll_never_overshoots_the_deadline_by_more_than_half_a_second(double remaining, int expected)
    {
        // A long-poll may return a few ms earlier than expected: a tiny remainder must not open another full poll.
        Assert.Equal(expected, Commands.WaitCommand.NextPollSeconds(TimeSpan.FromSeconds(remaining), TimeSpan.FromSeconds(60)));
    }

    internal static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>
    /// The first <paramref name="failures"/> requests fail: connection refused, a client timeout, or a gateway status
    /// (502/503/504, plain text as a proxy sends it); then the server answers.
    /// </summary>
    private sealed class FailingFirst(HttpMessageHandler inner, int failures, string failure = "refused") : DelegatingHandler(inner)
    {
        int left = failures;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Decrement(ref left) < 0)
            {
                return base.SendAsync(request, cancellationToken);
            }
            return failure switch
            {
                "refused" => throw new HttpRequestException("connection refused", new SocketException((int)SocketError.ConnectionRefused)),
                "client-timeout" => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"),
                _ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)int.Parse(failure, System.Globalization.CultureInfo.InvariantCulture))
                {
                    Content = new StringContent("bad gateway", System.Text.Encoding.UTF8, "text/plain"),
                }),
            };
        }

        protected override void Dispose(bool disposing)
        {
        }
    }

    /// <summary>The first <paramref name="empties"/> long-polls return [] at once, then the server answers.</summary>
    private sealed class EmptyFirst(HttpMessageHandler inner, int empties) : DelegatingHandler(inner)
    {
        int left = empties;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.AbsolutePath.EndsWith("/inbox/wait", StringComparison.Ordinal) && Interlocked.Decrement(ref left) >= 0
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json") })
                : base.SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
        }
    }

    private sealed class CountingHandler(HttpMessageHandler inner, FakeTimeProvider? time = null) : DelegatingHandler(inner)
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public int Count(Func<HttpRequestMessage, bool> predicate) => Requests.Count(predicate);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }
            // Charge each poll one second regardless of server or CI scheduling delays (T-28).
            if (time is not null && request.RequestUri!.AbsolutePath.EndsWith("/inbox/wait", StringComparison.Ordinal))
            {
                time.Advance(TimeSpan.FromSeconds(1));
            }
            return base.SendAsync(request, cancellationToken);
        }

        // The inner handler belongs to the TestServer: the harness disposes it.
        protected override void Dispose(bool disposing)
        {
        }
    }
}
