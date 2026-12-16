using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class MessagesEndpointsTests
{
    private static async Task<(TestApp App, string Pid, HttpClient Dev, HttpClient Tester)> SetupAsync()
    {
        var app = await TestApp.StartAsync();
        var pid = (await app.InitProjectAsync()).Project.Id;
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");
        return (app, pid, dev, tester);
    }

    private static SendMessageRequest Handoff(string? key = null) => new()
    {
        To = ["tester"],
        Type = MessageType.Handoff,
        Body = "Login ready",
        Thread = "login",
        Refs = [new RefDto { Kind = RefKind.Branch, Value = "feat/login", Pushed = true }],
        IdempotencyKey = key,
    };

    [Fact]
    public async Task Send_is_201_and_idempotent_resend_is_200_with_same_message()
    {
        var (app, pid, dev, _) = await SetupAsync();
        await using var _ = app;

        var first = await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff("k1"));
        var second = await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff("k1"));

        Assert.Equal(201, (int)first.StatusCode);
        Assert.Equal(200, (int)second.StatusCode);
        var m1 = await first.ReadAsync<MessageDto>();
        Assert.Equal(m1.Id, (await second.ReadAsync<MessageDto>()).Id);
        Assert.Equal(["tester@default"], m1.Recipients);
    }

    [Fact]
    public async Task Inbox_ack_get_and_thread()
    {
        var (app, pid, dev, tester) = await SetupAsync();
        await using var _ = app;
        var sent = await (await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff())).ReadAsync<MessageDto>();

        var inbox = await tester.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, pid), TeamJson.Options);
        Assert.Equal(sent.Id, Assert.Single(inbox!).Id);
        Assert.NotNull(inbox![0].Receipt!.DeliveredAt);

        var ack = await tester.PostAsync(Api.P(Routes.MessageAck, pid, ("messageId", sent.Id)), null);
        Assert.Equal(204, (int)ack.StatusCode);
        Assert.Empty((await tester.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, pid), TeamJson.Options))!);
        Assert.Single((await tester.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, pid) + "?unackedOnly=false", TeamJson.Options))!);

        var bulk = await tester.PostJsonAsync(Api.P(Routes.MessagesAck, pid), new AckRequest([sent.Id]));
        Assert.Equal(204, (int)bulk.StatusCode);

        var bySender = await dev.GetFromJsonAsync<MessageDto>(Api.P(Routes.Message, pid, ("messageId", sent.Id)), TeamJson.Options);
        Assert.NotNull(Assert.Single(bySender!.Receipts!).AckedAt);

        var thread = await dev.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Thread, pid, ("thread", "login")), TeamJson.Options);
        Assert.Single(thread!);
    }

    [Fact]
    public async Task Thread_read_with_replyTo_gives_only_the_replies_to_that_message()
    {
        // Server 0.3 (T-14): GET threads/{thread}?replyTo=<id>.
        var (app, pid, dev, tester) = await SetupAsync();
        await using var _ = app;
        var q = await (await dev.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["tester"], Type = MessageType.Question, Body = "which db?", Thread = "login",
        })).ReadAsync<MessageDto>();
        await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff());
        var a = await (await tester.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["dev-1"], Type = MessageType.Answer, Body = "sqlite", Thread = "login", ReplyTo = q.Id,
        })).ReadAsync<MessageDto>();

        var replies = await dev.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Thread, pid, ("thread", "login")) + $"?replyTo={q.Id}", TeamJson.Options);
        var none = await dev.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Thread, pid, ("thread", "login")) + $"?replyTo={a.Id}", TeamJson.Options);
        var all = await dev.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Thread, pid, ("thread", "login")), TeamJson.Options);

        Assert.Equal(a.Id, Assert.Single(replies!).Id);
        Assert.Empty(none!);
        Assert.Equal(3, all!.Count);
        // An empty filter is a client bug, not 'no filter' (architect, T-14 QA).
        var empty = await dev.GetAsync(Api.P(Routes.Thread, pid, ("thread", "login")) + "?replyTo=");
        Assert.Equal(400, (int)empty.StatusCode);
        Assert.Contains("validation_error", await empty.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        // pr-t14 review 3: blank and repeated filters are client bugs too.
        foreach (var query in new[] { "?replyTo=%20%20", $"?replyTo={q.Id}&replyTo={a.Id}", $"?replyTo={q.Id}&replyTo={q.Id}" })
        {
            var bad = await dev.GetAsync(Api.P(Routes.Thread, pid, ("thread", "login")) + query);
            Assert.True(400 == (int)bad.StatusCode, query);
            var body = await bad.Content.ReadAsStringAsync();
            Assert.Contains("validation_error", body, StringComparison.Ordinal);
            Assert.Contains("replyTo", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Thread_replyTo_filter_excludes_other_threads_and_other_projects()
    {
        // QA (T-14 item 9): a reply to the question in another thread is not returned; an id from another project gives
        // nothing, and project 1's token cannot read project 2's thread.
        var (app, pid, dev, tester) = await SetupAsync();
        await using var _ = app;
        var q = await (await dev.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["tester"], Type = MessageType.Question, Body = "which db?", Thread = "perm-dev-1",
        })).ReadAsync<MessageDto>();
        var inThread = await (await tester.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["dev-1"], Type = MessageType.Answer, Body = "no", Thread = "perm-dev-1", ReplyTo = q.Id,
        })).ReadAsync<MessageDto>();
        var elsewhere = await tester.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest
        {
            To = ["dev-1"], Type = MessageType.Answer, Body = "yes", Thread = "other", ReplyTo = q.Id,
        });
        Assert.True(elsewhere.IsSuccessStatusCode, await elsewhere.Content.ReadAsStringAsync());

        var thread = Api.P(Routes.Thread, pid, ("thread", "perm-dev-1"));
        var replies = await dev.GetFromJsonAsync<List<MessageDto>>(thread + $"?replyTo={q.Id}", TeamJson.Options);
        Assert.Equal(inThread.Id, Assert.Single(replies!).Id);

        // An empty value is a validation error, not an empty list (T-14 follow-up).
        var empty = await dev.GetAsync(thread + "?replyTo=");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("replyTo", await empty.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        foreach (var bad in new[] { "?replyTo=%20%20", $"?replyTo={q.Id}&replyTo={inThread.Id}" })
        {
            var res = await dev.GetAsync(thread + bad);
            Assert.True(res.StatusCode == System.Net.HttpStatusCode.BadRequest, $"{bad}: {(int)res.StatusCode}");
        }

        // Another project with its own question: its id read through this project gives nothing, and the other way round.
        var pid2 = (await app.InitProjectAsync("other-shop")).Project.Id;
        var (dev2, _) = await app.JoinAsync(pid2, "dev-1");
        var (tester2, _) = await app.JoinAsync(pid2, "tester", role: "tester");
        var q2 = await (await dev2.PostJsonAsync(Api.P(Routes.Messages, pid2), new SendMessageRequest
        {
            To = ["tester"], Type = MessageType.Question, Body = "?", Thread = "perm-dev-1",
        })).ReadAsync<MessageDto>();
        await tester2.PostJsonAsync(Api.P(Routes.Messages, pid2), new SendMessageRequest
        {
            To = ["dev-1"], Type = MessageType.Answer, Body = "yes", Thread = "perm-dev-1", ReplyTo = q2.Id,
        });
        Assert.Empty((await dev.GetFromJsonAsync<List<MessageDto>>(thread + $"?replyTo={q2.Id}", TeamJson.Options))!);
        var cross = await dev.GetAsync(Api.P(Routes.Thread, pid2, ("thread", "perm-dev-1")) + $"?replyTo={q2.Id}");
        Assert.False(cross.IsSuccessStatusCode); // project 1's token does not read project 2
    }

    [Fact]
    public async Task Wait_returns_200_as_soon_as_a_message_is_sent()
    {
        var (app, pid, dev, tester) = await SetupAsync();
        await using var _ = app;

        var wait = tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=30");
        await Task.Delay(100);
        var sw = Stopwatch.StartNew();
        await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff());
        var res = await wait.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(200, (int)res.StatusCode);
        // Woken by the send, not by the 30 s timeout (T-20: 5 s separates the two on a slow CI runner; the SC-001 p95
        // budget is measured in E2E LoadTests).
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"SC-001: woken after {sw.Elapsed} (timeout 30 s)");
        Assert.Single(await res.ReadAsync<List<MessageDto>>());
    }

    [Fact]
    public async Task Wait_returns_204_on_timeout_and_validates_range()
    {
        var (app, pid, _, tester) = await SetupAsync();
        await using var _ = app;

        var res = await tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=1");
        Assert.Equal(204, (int)res.StatusCode);

        await HttpAssert.ErrorAsync(await tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=0"), 400, ErrorCodes.ValidationError);
        await HttpAssert.ErrorAsync(await tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=121"), 400, ErrorCodes.ValidationError);
    }

    [Fact]
    public async Task Send_errors_map_to_problem_json()
    {
        var (app, pid, dev, _) = await SetupAsync();
        await using var _ = app;

        var unknown = await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff() with { To = ["ghost"] });
        await HttpAssert.ErrorAsync(unknown, 404, ErrorCodes.RecipientNotFound);

        var big = await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff() with { Body = new string('x', 70000) });
        await HttpAssert.ErrorAsync(big, 413, ErrorCodes.MessageTooLarge);

        var badType = await dev.PostAsync(Api.P(Routes.Messages, pid),
            new StringContent("""{"to":["tester"],"type":"nope","body":"x"}""", System.Text.Encoding.UTF8, "application/json"));
        await HttpAssert.ErrorAsync(badType, 400, ErrorCodes.ValidationError);
    }
}
