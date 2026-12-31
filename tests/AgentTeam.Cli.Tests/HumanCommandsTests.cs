using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class HumanCommandsTests
{
    [Fact]
    public async Task Default_identity_is_human_and_directive_comes_first()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");
        await h.RunAsync("--as", "tester", "send", "dev-1", "regular info");

        var directive = (await h.RunAsync("send", "dev-1", "logout first", "--type", "directive", "--json")).Json<MessageDto>();
        var inbox = (await h.RunAsync("--as", "dev-1", "inbox", "--json")).Json<List<MessageDto>>();

        Assert.Equal("human", directive.From);
        Assert.Equal(directive.Id, inbox[0].Id);
    }

    [Fact]
    public async Task Ask_waits_for_the_answer_and_prints_it()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");

        using var ask = h.Start("ask", "tester", "how far along are you?", "--wait", "30");
        var question = await WaitForQuestionAsync(h, "tester");
        var answer = await h.RunAsync("--as", "tester", "answer", question.Id, "tests at 50%");
        var res = await ask.Completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, answer.ExitCode);
        Assert.Equal(0, res.ExitCode);
        Assert.Contains("tests at 50%", res.Out);
        Assert.Contains("answer", res.Out);
    }

    [Fact]
    public async Task Ask_keeps_waiting_beyond_one_server_call_without_asking_twice()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");
        var env = h.Environment() with { MaxAskPerCall = TimeSpan.FromSeconds(1), PollInterval = TimeSpan.FromMilliseconds(100) };

        using var ask = Cli.Start(env, ["ask", "tester", "question", "--wait", "10", "--json"]);
        var question = await WaitForQuestionAsync(h, "tester");
        await Task.Delay(1500);
        await h.RunAsync("--as", "tester", "answer", question.Id, "here I am");
        var res = await ask.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        var questions = (await h.RunAsync("--as", "tester", "inbox", "--json")).Json<List<MessageDto>>();

        var response = JsonSerializer.Deserialize<AskResponse>(res.Out, TeamJson.Options)!;
        Assert.Equal(0, res.ExitCode);
        Assert.Equal("here I am", response.Answer!.Body);
        Assert.Equal(question.Id, response.Question.Id);
        Assert.Single(questions, m => m.Type == MessageType.Question);
    }

    [Fact]
    public async Task Ask_times_out_with_exit_10_and_names_the_question()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("tester", "tester");

        var res = await h.RunAsync("ask", "tester", "are you there?", "--wait", "1");
        var question = Assert.Single((await h.RunAsync("--as", "tester", "inbox", "--json")).Json<List<MessageDto>>());

        Assert.Equal(10, res.ExitCode);
        Assert.StartsWith("error[wait_timeout]", res.Error);
        Assert.Contains(question.Id, res.Error);
    }

    [Fact]
    public async Task Answer_replies_to_the_asker_in_the_question_thread()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");
        var question = (await h.RunAsync("--as", "dev-1", "send", "tester", "do we need login?", "--type", "question", "--thread", "login", "--json"))
            .Json<MessageDto>();
        var info = (await h.RunAsync("--as", "dev-1", "send", "tester", "just info", "--json")).Json<MessageDto>();

        var answer = (await h.RunAsync("--as", "tester", "answer", question.Id, "yes", "--json")).Json<MessageDto>();
        var notAQuestion = await h.RunAsync("--as", "tester", "answer", info.Id, "boh");

        Assert.Equal(MessageType.Answer, answer.Type);
        Assert.Equal(question.Id, answer.ReplyTo);
        Assert.Equal("login", answer.Thread);
        Assert.Equal(["dev-1@default"], answer.To);
        Assert.Equal(2, notAQuestion.ExitCode);
    }

    /// <summary>012: every place where the human or an agent reads the answer says whose place it took.</summary>
    [Fact]
    public async Task An_answer_in_an_agents_place_says_so()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("dev-2");
        await h.JoinAsync("tester", "tester");
        async Task<string> AskAsync() => (await h.RunAsync("--as", "dev-1", "send", "tester,dev-2", "which port?", "--type", "question", "--json"))
            .Json<MessageDto>().Id;

        var question = await AskAsync();
        var answer = await h.RunAsync("answer", question, "5199");
        var sent = await h.RunAsync("send", "dev-1", "5200", "--type", "answer", "--reply-to", await AskAsync());
        var inbox = await h.RunAsync("--as", "dev-1", "inbox");
        var late = await h.RunAsync("--as", "tester", "answer", question, "8080");

        Assert.Contains(" sent to dev-1@default in place of tester and dev-2  thread=", answer.Out, StringComparison.Ordinal);
        Assert.Contains(" answer → dev-1@default in place of tester and dev-2  thread=", sent.Out, StringComparison.Ordinal);
        Assert.Contains("human, in place of tester and dev-2 → dev-1@default", inbox.Out, StringComparison.Ordinal);
        Assert.StartsWith("error[already_answered]", late.Error, StringComparison.Ordinal);
        Assert.Contains("answered by human", late.Error, StringComparison.Ordinal);
        Assert.Contains("5199", late.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Watch_streams_filtered_events_until_cancelled()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");

        using var watch = h.Start("watch", "--thread", "login");
        await h.RunAsync("--as", "dev-1", "send", "tester", "off topic", "--thread", "other-topic");
        await h.RunAsync("--as", "dev-1", "send", "tester", "Login ready", "--type", "handoff", "--thread", "login");
        await watch.WaitForOutputAsync("Login ready");
        watch.Cancel();
        var res = await watch.Completion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, res.ExitCode);
        Assert.Contains("handoff  dev-1@default → tester  thread=login", res.Out);
        Assert.DoesNotContain("off topic", res.Out);
    }

    [Fact]
    public async Task Watch_prints_non_message_events_on_one_line_and_json_lines()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        using var human = h.Start("watch");
        using var json = h.Start("watch", "--json");
        await h.JoinAsync("dev-1");
        await human.WaitForOutputAsync("agent.joined");
        await json.WaitForOutputAsync("agent.joined");
        human.Cancel();
        json.Cancel();
        var humanOut = (await human.Completion).Out;
        var lines = (await json.Completion).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Contains(humanOut.Split('\n'), l => l.Contains("agent.joined", StringComparison.Ordinal) && l.Contains("dev-1", StringComparison.Ordinal));
        Assert.Contains(lines.Select(l => JsonSerializer.Deserialize<EventDto>(l, TeamJson.Options)!), e => e.Kind == EventKinds.AgentJoined);
    }

    [Fact]
    public async Task Watch_reconnects_with_Last_Event_ID_when_the_stream_drops()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        var cutter = new StreamCutter(h.Handler);
        var env = h.Environment() with { HttpHandler = cutter, PollInterval = TimeSpan.FromMilliseconds(50) };

        using var watch = Cli.Start(env, ["watch", "--json"]);
        await watch.WaitForOutputAsync("agent.joined");
        await h.RunAsync("send", "dev-1", "after the drop");
        await watch.WaitForOutputAsync("after the drop");
        watch.Cancel();
        var res = await watch.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        var ids = res.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => JsonSerializer.Deserialize<EventDto>(l, TeamJson.Options)!.Id).ToList();

        Assert.True(cutter.Requests.Count >= 2);
        Assert.Null(cutter.Requests[0]);
        Assert.Equal(ids[0], cutter.Requests[1]);
        Assert.Equal(ids.Distinct().Count(), ids.Count);
    }

    private static async Task<MessageDto> WaitForQuestionAsync(CliHarness h, string agent)
    {
        for (var i = 0; i < 200; i++)
        {
            var inbox = (await h.RunAsync("--as", agent, "inbox", "--json")).Json<List<MessageDto>>();
            if (inbox.FirstOrDefault(m => m.Type == MessageType.Question) is { } q)
            {
                return q;
            }
            await Task.Delay(25);
        }
        throw new TimeoutException("No question arrived.");
    }

    /// <summary>Cuts the first SSE stream after the first event; records the Last-Event-ID of every connection.</summary>
    private sealed class StreamCutter(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        public List<string?> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isStream = request.RequestUri!.AbsolutePath.EndsWith("/events/stream", StringComparison.Ordinal);
            var first = false;
            if (isStream)
            {
                lock (Requests)
                {
                    first = Requests.Count == 0;
                    Requests.Add(request.Headers.TryGetValues("Last-Event-ID", out var v) ? v.Single() : null);
                }
            }
            var response = await base.SendAsync(request, cancellationToken);
            if (first)
            {
                var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                var content = new StreamContent(new CutAfterFirstEvent(body));
                foreach (var header in response.Content.Headers)
                {
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
                response.Content = content;
            }
            return response;
        }

        protected override void Dispose(bool disposing)
        {
        }
    }

    private sealed class CutAfterFirstEvent(Stream inner) : Stream
    {
        private readonly List<byte> seen = [];
        private bool cut;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (cut)
            {
                throw new IOException("stream cut by the test");
            }
            // One byte at a time, up to the end of the first event ("\n\n").
            var one = new byte[1];
            var n = await inner.ReadAsync(one, cancellationToken);
            if (n == 0)
            {
                return 0;
            }
            seen.Add(one[0]);
            buffer.Span[0] = one[0];
            if (seen.Count >= 2 && seen[^1] == '\n' && seen[^2] == '\n')
            {
                cut = true;
            }
            return 1;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
