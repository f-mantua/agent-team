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
    public async Task Wait_returns_200_within_2s_of_send()
    {
        var (app, pid, dev, tester) = await SetupAsync();
        await using var _ = app;

        var wait = tester.GetAsync(Api.P(Routes.InboxWait, pid) + "?timeoutSeconds=30");
        await Task.Delay(100);
        var sw = Stopwatch.StartNew();
        await dev.PostJsonAsync(Api.P(Routes.Messages, pid), Handoff());
        var res = await wait.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(200, (int)res.StatusCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));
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
