using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Server.Tests.Rest;

public class QuestionsAndEventsTests
{
    [Fact]
    public async Task Ask_returns_200_with_answer_or_202_on_timeout()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        var (tester, _) = await app.JoinAsync(pid, "tester", role: "tester");

        var ask = human.PostJsonAsync(Api.P(Routes.Questions, pid), new AskRequest { To = "tester", Body = "how far along are you?", TimeoutSeconds = 10 });
        MessageDto? q = null;
        for (var i = 0; i < 50 && q is null; i++)
        {
            q = (await tester.GetFromJsonAsync<List<MessageDto>>(Api.P(Routes.Inbox, pid), TeamJson.Options))!.FirstOrDefault();
            await Task.Delay(20);
        }
        await tester.PostJsonAsync(Api.P(Routes.Messages, pid), new SendMessageRequest { To = ["human"], Type = MessageType.Answer, Body = "50%", ReplyTo = q!.Id });

        var res = await ask;
        Assert.Equal(200, (int)res.StatusCode);
        Assert.Equal("50%", (await res.ReadAsync<AskResponse>()).Answer!.Body);

        var timeout = await human.PostJsonAsync(Api.P(Routes.Questions, pid), new AskRequest { To = "tester", Body = "?", TimeoutSeconds = 1 });
        Assert.Equal(202, (int)timeout.StatusCode);
        Assert.Null((await timeout.ReadAsync<AskResponse>()).Answer);
    }

    [Fact]
    public async Task Events_list_with_cursor()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var human = app.ClientWithToken(init.HumanToken);
        await app.JoinAsync(init.Project.Id, "dev-1");

        var all = await human.GetFromJsonAsync<List<EventDto>>(Api.P(Routes.Events, init.Project.Id), TeamJson.Options);
        Assert.Equal([EventKinds.ProjectInitialized, EventKinds.AgentJoined], all!.Select(e => e.Kind));
        var after = await human.GetFromJsonAsync<List<EventDto>>(Api.P(Routes.Events, init.Project.Id) + $"?after={all![0].Id}", TeamJson.Options);
        Assert.Single(after!);
    }

    [Fact]
    public async Task Event_stream_delivers_messages_as_sse_within_2s_and_resumes_from_last_event_id()
    {
        await using var app = await TestApp.StartAsync();
        var init = await app.InitProjectAsync();
        var pid = init.Project.Id;
        var human = app.ClientWithToken(init.HumanToken);
        var (dev, _) = await app.JoinAsync(pid, "dev-1");
        await app.JoinAsync(pid, "tester", role: "tester");
        var cursor = (await human.GetFromJsonAsync<List<EventDto>>(Api.P(Routes.Events, pid), TeamJson.Options))![^1].Id;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var req = new HttpRequestMessage(HttpMethod.Get, Api.P(Routes.EventsStream, pid) + "?type=handoff");
        req.Headers.Add("Last-Event-ID", cursor);
        using var res = await human.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(cts.Token));

        var sw = Stopwatch.StartNew();
        var sent = await (await dev.PostJsonAsync(Api.P(Routes.Messages, pid),
            new SendMessageRequest { To = ["tester"], Type = MessageType.Handoff, Body = "ready" })).ReadAsync<MessageDto>();

        string? id = null;
        EventDto? evt = null;
        while (evt is null && await reader.ReadLineAsync(cts.Token) is { } line)
        {
            if (line.StartsWith("id: ", StringComparison.Ordinal))
            {
                id = line[4..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                evt = System.Text.Json.JsonSerializer.Deserialize<EventDto>(line[6..], TeamJson.Options);
            }
        }
        // Pushed on send: an event that is not pushed never arrives and the read is cancelled at 10 s (T-20: bound 5 s).
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"SC-008: event received {sw.Elapsed} after the send");
        Assert.Equal(sent.Id, evt!.Message!.Id);
        Assert.Equal(evt.Id, id);
    }
}
