using System.Diagnostics;
using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>SC-001 / SC-007: 20 agenti in attesa, consegna p95 sotto i 2 secondi.</summary>
public class LoadTests
{
    [Fact]
    public async Task Twenty_waiting_agents_are_woken_within_two_seconds_p95()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("load");
        var agents = Enumerable.Range(1, 20).Select(i => ($"agent-{i}", "dev")).ToArray();
        var pid = await h.InitProjectAsync(dir, "load", agents);
        var human = h.Http(h.Token(pid, "human"));

        var latencies = new List<TimeSpan>();
        for (var round = 0; round < 3; round++)
        {
            var waits = agents.Select(a => Task.Run(async () =>
            {
                using var http = h.Http(h.Token(pid, a.Item1));
                var res = await http.GetAsync(Routes.Fill(Routes.InboxWait, ("projectId", pid)) + "?timeoutSeconds=30");
                var woke = Stopwatch.GetTimestamp();
                var messages = await E2EHarness.ReadAsync<List<MessageDto>>(res);
                await http.PostAsJsonAsync(Routes.Fill(Routes.MessagesAck, ("projectId", pid)), new AckRequest([.. messages.Select(m => m.Id)]), TeamJson.Options);
                return woke;
            })).ToList();
            await Task.Delay(300);

            var sentAt = Stopwatch.GetTimestamp();
            await human.PostAsJsonAsync(Routes.Fill(Routes.Messages, ("projectId", pid)),
                new SendMessageRequest { To = ["@all"], Type = MessageType.Directive, Body = $"giro {round}" }, TeamJson.Options);
            foreach (var woke in await Task.WhenAll(waits))
            {
                latencies.Add(Stopwatch.GetElapsedTime(sentAt, woke));
            }
        }

        var p95 = latencies.Order().ElementAt((int)Math.Ceiling(latencies.Count * 0.95) - 1);
        Assert.True(p95 < TimeSpan.FromSeconds(2), $"p95 = {p95.TotalMilliseconds} ms");
    }
}
