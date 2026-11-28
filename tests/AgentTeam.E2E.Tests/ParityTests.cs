using System.Net.Http.Json;
using System.Text.Json;
using AgentTeam.Contracts;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// US3 / SC-006: la stessa operazione da REST, MCP e CLI dà lo stesso risultato e lo stesso codice
/// d'errore. Esito normalizzato: "ok" oppure il codice d'errore.
/// </summary>
public class ParityTests : IAsyncLifetime
{
    private E2EHarness _h = null!;
    private string _dir = null!;
    private string _pid = null!;
    private HttpClient _rest = null!;
    private McpClient _mcp = null!;
    private TaskDto _claimed = null!;

    public async ValueTask InitializeAsync()
    {
        _h = await E2EHarness.StartAsync();
        _dir = _h.NewProjectDir("parity");
        _pid = await _h.InitProjectAsync(_dir, "parity", ("dev-1", "dev"), ("dev-2", "dev"), ("tester", "tester"));
        _rest = _h.Http(_h.Token(_pid, "dev-1"));

        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri($"{_h.ServerUrl}{Routes.Fill(Routes.Mcp, ("projectId", _pid))}"),
            TransportMode = HttpTransportMode.StreamableHttp,
        });
        _mcp = await McpClient.CreateAsync(transport);
        // Il join MCP con lo stesso nome riprende l'agente: si rigenera il token per REST e CLI.
        await _mcp.CallToolAsync(McpToolNames.Join, Args(new { name = "dev-1", role = "dev", cliKind = "claude" }));
        await _h.TeamAsync(_dir, "join", "dev-1", "--role", "dev", "--cli", "copilot");
        _rest = _h.Http(_h.Token(_pid, "dev-1"));
        await _mcp.CallToolAsync(McpToolNames.Join, Args(new { name = "dev-1", role = "dev", cliKind = "claude" }));

        // Fixture condivisa: un task già preso da dev-2 e una prenotazione di dev-2.
        await _h.TeamAsync(_dir, "--as", "human", "task", "add", "Contesa");
        _claimed = (await _h.TeamAsync(_dir, "--as", "dev-2", "--json", "task", "claim", "T-1")).Json<TaskDto>();
        await _h.TeamAsync(_dir, "--as", "dev-2", "reserve", "src/**");
    }

    public async ValueTask DisposeAsync()
    {
        await _mcp.DisposeAsync();
        _rest.Dispose();
        await _h.DisposeAsync();
    }

    private static Dictionary<string, object?> Args(object args) =>
        JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, TeamJson.Options), TeamJson.Options)!;

    private static async Task<(string Outcome, string Body)> RestAsync(Task<HttpResponseMessage> call)
    {
        var res = await call;
        var body = await res.Content.ReadAsStringAsync();
        return res.IsSuccessStatusCode ? ("ok", body) : (JsonSerializer.Deserialize<TeamErrorDto>(body, TeamJson.Options)!.Code, body);
    }

    private async Task<(string Outcome, string Body)> McpAsync(string tool, object args)
    {
        // La sessione MCP è legata a dev-1; si ricollega se un join di altra superficie l'ha invalidata.
        var res = await _mcp.CallToolAsync(tool, Args(args));
        var text = string.Concat(res.Content.OfType<TextContentBlock>().Select(t => t.Text));
        if (res.IsError == true && text.Contains(ErrorCodes.NotJoined, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("sessione MCP non legata: " + text);
        }
        return res.IsError == true ? (JsonSerializer.Deserialize<TeamErrorDto>(text, TeamJson.Options)!.Code, text) : ("ok", text);
    }

    private async Task<(string Outcome, string Body)> CliAsync(params string[] args)
    {
        var run = await _h.TeamAsync(_dir, ["--as", "dev-1", "--json", .. args]);
        if (run.ExitCode == 0)
        {
            return ("ok", run.Out);
        }
        var code = JsonSerializer.Deserialize<TeamErrorDto>(run.Out, TeamJson.Options)!.Code;
        Assert.Equal(ErrorCatalog.ExitCode(code), run.ExitCode);
        return (code, run.Out);
    }

    private static void Same(string expected, params (string Outcome, string Body)[] results) =>
        Assert.All(results, r => Assert.True(r.Outcome == expected, $"atteso {expected}, ottenuto {r.Outcome}: {r.Body}"));

    private string P(string template, params (string, string)[] more) => Routes.Fill(template, [("projectId", _pid), .. more]);

    [Fact]
    public async Task Send_produces_the_same_envelope_from_every_surface()
    {
        var rest = await RestAsync(_rest.PostAsJsonAsync(P(Routes.Messages), new SendMessageRequest
        {
            To = ["tester"],
            Type = MessageType.Handoff,
            Body = "parità",
            Thread = "parity",
            Refs = [new RefDto { Kind = RefKind.Branch, Value = "feat/x", Pushed = true }],
        }, TeamJson.Options));
        var mcp = await McpAsync(McpToolNames.SendMessage, new
        {
            to = new[] { "tester" }, type = "handoff", body = "parità", thread = "parity",
            refs = new[] { new { kind = "branch", value = "feat/x", pushed = true } },
        });
        var cli = await CliAsync("send", "tester", "parità", "--type", "handoff", "--thread", "parity", "--ref", "branch:feat/x:pushed");
        Same("ok", rest, mcp, cli);

        var messages = new[] { rest, mcp, cli }.Select(r => JsonSerializer.Deserialize<MessageDto>(r.Body, TeamJson.Options)!).ToList();
        Assert.Equal(3, messages.Select(m => m.Id).Distinct().Count());
        Assert.Single(messages.Select(m => JsonSerializer.Serialize(m with { Id = "", CreatedAt = default, Receipt = null, Receipts = null }, TeamJson.Options)).Distinct());
    }

    [Fact]
    public async Task Unknown_recipient_is_the_same_error_everywhere() => Same(ErrorCodes.RecipientNotFound,
        await RestAsync(_rest.PostAsJsonAsync(P(Routes.Messages), new SendMessageRequest { To = ["ghost"], Type = MessageType.Info, Body = "x" }, TeamJson.Options)),
        await McpAsync(McpToolNames.SendMessage, new { to = new[] { "ghost" }, type = "info", body = "x" }),
        await CliAsync("send", "ghost", "x"));

    [Fact]
    public async Task Broadcast_forbidden_everywhere() => Same(ErrorCodes.BroadcastForbidden,
        await RestAsync(_rest.PostAsJsonAsync(P(Routes.Messages), new SendMessageRequest { To = ["@all"], Type = MessageType.Info, Body = "x" }, TeamJson.Options)),
        await McpAsync(McpToolNames.SendMessage, new { to = new[] { "@all" }, type = "info", body = "x" }),
        await CliAsync("send", "@all", "x"));

    [Fact]
    public async Task Body_too_large_everywhere()
    {
        var big = new string('x', 70_000);
        Same(ErrorCodes.MessageTooLarge,
            await RestAsync(_rest.PostAsJsonAsync(P(Routes.Messages), new SendMessageRequest { To = ["tester"], Type = MessageType.Info, Body = big }, TeamJson.Options)),
            await McpAsync(McpToolNames.SendMessage, new { to = new[] { "tester" }, type = "info", body = big }),
            await CliAsync("send", "tester", big));
    }

    [Fact]
    public async Task Task_not_found_everywhere() => Same(ErrorCodes.TaskNotFound,
        await RestAsync(_rest.GetAsync(P(Routes.Task, ("taskId", "T-99")))),
        await McpAsync(McpToolNames.GetTask, new { id = "T-99" }),
        await CliAsync("task", "show", "T-99"));

    [Fact]
    public async Task Claiming_a_taken_task_is_the_same_conflict_everywhere() => Same(ErrorCodes.TaskAlreadyClaimed,
        await RestAsync(_rest.PostAsJsonAsync(P(Routes.TaskClaim, ("taskId", _claimed.Number)), new ClaimTaskRequest(), TeamJson.Options)),
        await McpAsync(McpToolNames.ClaimTask, new { id = _claimed.Number }),
        await CliAsync("task", "claim", _claimed.Number));

    [Fact]
    public async Task Invalid_transition_everywhere() => Same(ErrorCodes.InvalidTransition,
        await RestAsync(_rest.PostAsJsonAsync(P(Routes.TaskStatus, ("taskId", _claimed.Number)), new UpdateTaskStatusRequest { Status = TaskState.Done }, TeamJson.Options)),
        await McpAsync(McpToolNames.UpdateTaskStatus, new { id = _claimed.Number, status = "done" }),
        await CliAsync("task", "move", _claimed.Number, "done"));

    [Fact]
    public async Task Missing_contract_everywhere() => Same(ErrorCodes.ContractNotFound,
        await RestAsync(_rest.GetAsync(P(Routes.Contract, ("name", "nope")))),
        await McpAsync(McpToolNames.GetContract, new { name = "nope" }),
        await CliAsync("contract", "show", "nope"));

    [Fact]
    public async Task Reservation_conflict_everywhere() => Same(ErrorCodes.ReservationConflict,
        await RestAsync(_rest.PostAsJsonAsync(P(Routes.Reservations), new ReserveFilesRequest { Patterns = ["src/a.cs"] }, TeamJson.Options)),
        await McpAsync(McpToolNames.ReserveFiles, new { patterns = new[] { "src/a.cs" } }),
        await CliAsync("reserve", "src/a.cs"));

    [Fact]
    public async Task Inbox_is_the_same_list_everywhere()
    {
        await _h.TeamAsync(_dir, "--as", "tester", "send", "dev-1", "uno");
        await _h.TeamAsync(_dir, "--as", "human", "send", "dev-1", "due", "--type", "directive");
        var rest = await RestAsync(_rest.GetAsync(P(Routes.Inbox)));
        var mcp = await McpAsync(McpToolNames.ReadInbox, new { });
        var cli = await CliAsync("inbox");
        Same("ok", rest, mcp, cli);

        var ids = new[] { rest, mcp, cli }.Select(r => string.Join(",", JsonSerializer.Deserialize<List<MessageDto>>(r.Body, TeamJson.Options)!.Select(m => m.Id))).ToList();
        Assert.Single(ids.Distinct());
        Assert.StartsWith(JsonSerializer.Deserialize<List<MessageDto>>(rest.Body, TeamJson.Options)!
            .Single(m => m.Type == MessageType.Directive).Id, ids[0]);
    }
}
