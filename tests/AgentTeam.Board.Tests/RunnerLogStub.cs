using System.Text.Json;
using System.Web;
using AgentTeam.Contracts;
using Microsoft.Playwright;

namespace AgentTeam.Board.Tests;

/// <summary>
/// The server's runner-log endpoints (007 T020/T021, be-dev) as a browser-level stub: `GET /agents/{name}/runner-log`
/// (with `after` and `limit`) and `GET /agents/{name}/runner-turns`. Live lines are injected as `runner.log` events on the
/// page's `board:event` bus, the same way the page republishes the events of its runner stream.
/// </summary>
public sealed class RunnerLogStub
{
    private readonly object _gate = new();
    private readonly List<object> _lines = [];
    private int _seq;

    public bool HasRunner { get; set; } = true;
    public List<object> Turns { get; } = [];
    public List<string> LogRequests { get; } = [];

    public static object Line(int seq, string text, string kind = "cli", int? turn = 1, DateTimeOffset? at = null) =>
        new { seq, at = at ?? DateTimeOffset.UtcNow, turn, kind, text };

    public static object Turn(int turn, DateTimeOffset startedAt, DateTimeOffset? endedAt, string? outcome = "ok", decimal? cost = null) =>
        new { turn, runnerStartedAt = startedAt.AddMinutes(-1), startedAt, endedAt, outcome, exitCode = endedAt is null ? (int?)null : 0, costUsd = cost };

    /// <summary>Adds lines to what the stub returns and returns them as the objects a `runner.log` event carries.</summary>
    public object[] AddLines(params string[] texts)
    {
        lock (_gate)
        {
            var added = texts.Select(t => Line(++_seq, t)).ToArray();
            _lines.AddRange(added);
            return added;
        }
    }

    public async Task InstallAsync(IPage page)
    {
        await page.RouteAsync("**/agents/*/runner-log**", async route =>
        {
            var query = HttpUtility.ParseQueryString(new Uri(route.Request.Url).Query);
            var after = int.TryParse(query["after"], out var a) ? a : 0;
            object[] lines;
            lock (_gate)
            {
                LogRequests.Add(route.Request.Url);
                lines = [.. _lines.Where(l => JsonSerializer.SerializeToElement(l).GetProperty("seq").GetInt32() > after)];
            }
            await route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { lines, hasRunner = HasRunner }, TeamJson.Options),
            });
        });
        await page.RouteAsync("**/agents/*/runner-turns", async route =>
            await route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { turns = Turns }, TeamJson.Options),
            }));
    }

    /// <summary>Delivers a transient event to the page as its runner stream would.</summary>
    public static Task PublishAsync(IPage page, string kind, string agent, string payloadKey, object payloadValue) =>
        page.EvaluateAsync(
            "([kind, agent, key, json]) => document.dispatchEvent(new CustomEvent('board:event', { detail: { id: '', at: new Date().toISOString(), actor: 'runner', kind, data: { agent, [key]: JSON.parse(json) } } }))",
            new object[] { kind, agent, payloadKey, JsonSerializer.Serialize(payloadValue, TeamJson.Options) });

    public static Task PublishLinesAsync(IPage page, string agent, params object[] lines) =>
        PublishAsync(page, "runner.log", agent, "lines", lines);

    public static Task PublishTurnAsync(IPage page, string agent, object turn) =>
        PublishAsync(page, "runner.turn", agent, "turn", turn);
}
