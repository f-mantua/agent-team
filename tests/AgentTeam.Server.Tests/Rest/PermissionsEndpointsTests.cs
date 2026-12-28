using System.Net.Http.Json;
using AgentTeam.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Server.Tests.Rest;

/// <summary>010: contracts/permissions-api.md over HTTP. Who decides what is tested in Core (PermissionServiceTests).</summary>
public class PermissionsEndpointsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
    private static readonly CreatePermissionRequest Good = new()
    {
        Tool = "Bash", Request = "tool \"Bash\", input command=\"make\", in \"/w\"", Route = PermissionRoute.Lead, Reason = "not in the rules",
    };

    private sealed record Scene(TestApp App, FakeTimeProvider Clock, InitProjectResponse Init, HttpClient Dev, HttpClient Lead, HttpClient Human) : IAsyncDisposable
    {
        public string Pid => Init.Project.Id;

        public Task<HttpResponseMessage> AnswerAsync(HttpClient who, string id, object body) =>
            who.PostJsonAsync(Api.P(Routes.PermissionAnswer, Pid, ("permissionId", id)), body);

        public async Task<PermissionDto> CreateAsync(CreatePermissionRequest? request = null)
        {
            var res = await Dev.PostJsonAsync(Api.P(Routes.Permissions, Pid), request ?? Good);
            Assert.Equal(201, (int)res.StatusCode);
            return await res.ReadAsync<PermissionDto>();
        }

        public async Task<PermissionDto> GetAsync(string id) =>
            (await Dev.GetFromJsonAsync<PermissionDto>(Api.P(Routes.Permission, Pid, ("permissionId", id)), TeamJson.Options))!;

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private static async Task<Scene> SceneAsync()
    {
        var clock = new FakeTimeProvider(Start);
        var app = await TestApp.StartAsync(time: clock);
        var init = await app.InitProjectAsync();
        var (dev, _) = await app.JoinAsync(init.Project.Id, "dev-1");
        var (lead, _) = await app.JoinAsync(init.Project.Id, "tl", role: "lead");
        (await lead.PutAsJsonAsync(Api.P(Routes.MeStatus, init.Project.Id), new { status = "busy" }, TeamJson.Options)).EnsureSuccessStatusCode();
        return new Scene(app, clock, init, dev, lead, app.ClientWithToken(init.HumanToken));
    }

    [Fact]
    public async Task A_lead_approves_and_the_agents_poll_gets_it_after_the_window()
    {
        await using var s = await SceneAsync();
        var p = await s.CreateAsync(Good with { UndoSeconds = 10 });
        Assert.Equal((PermissionState.Lead, "dev-1@default"), (p.State, p.Agent));

        var res = await s.AnswerAsync(s.Lead, p.Id, new { verdict = "approve", reason = "needed" });

        Assert.Equal(200, (int)res.StatusCode);
        Assert.Equal(PermissionState.Undo, (await res.ReadAsync<PermissionDto>()).State);
        s.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(PermissionState.Allowed, (await s.GetAsync(p.Id)).State);
    }

    [Fact]
    public async Task The_states_and_verdicts_are_camel_case_words()
    {
        await using var s = await SceneAsync();
        var p = await s.CreateAsync();

        var json = await s.Dev.GetStringAsync(Api.P(Routes.Permission, s.Pid, ("permissionId", p.Id)), TestContext.Current.CancellationToken);

        Assert.Contains("\"state\":\"lead\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("serverRun", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Errors_have_the_codes_of_the_contract()
    {
        await using var s = await SceneAsync();
        var p = await s.CreateAsync();

        await HttpAssert.ErrorAsync(await s.AnswerAsync(s.Lead, p.Id, new { verdict = "approve" }), 400, ErrorCodes.ValidationError);
        await HttpAssert.ErrorAsync(await s.AnswerAsync(s.Lead, p.Id, new { verdict = "perhaps", reason = "x" }), 400, ErrorCodes.ValidationError);
        await HttpAssert.ErrorAsync(await s.Dev.PostJsonAsync(Api.P(Routes.Permissions, s.Pid), Good with { UndoSeconds = 0 }), 400, ErrorCodes.ValidationError);
        await HttpAssert.ErrorAsync(await s.AnswerAsync(s.Dev, p.Id, new { verdict = "approve", reason = "x" }), 403, ErrorCodes.Forbidden);
        await HttpAssert.ErrorAsync(await s.Human.PostJsonAsync(Api.P(Routes.Permissions, s.Pid), Good), 403, ErrorCodes.Forbidden);
        // The route is one of two strings, exactly: a number, a list of names or another case is not one of them.
        foreach (var route in (string[])["0", "1", "\"0\"", "\"lead, human\"", "\"lead,lead\"", "\"Lead\"", "\" lead\"", "\"\"", "null", "true", "{}"])
        {
            using var body = new StringContent($$"""{ "tool": "Bash", "request": "make", "reason": "x", "route": {{route}} }""", System.Text.Encoding.UTF8, "application/json");
            await HttpAssert.ErrorAsync(await s.Dev.PostAsync(Api.P(Routes.Permissions, s.Pid), body, TestContext.Current.CancellationToken), 400, ErrorCodes.ValidationError);
        }
        await HttpAssert.ErrorAsync(await s.AnswerAsync(s.Human, "nope", new { verdict = "deny" }), 404, ErrorCodes.PermissionNotFound);
        await HttpAssert.ErrorAsync(await s.AnswerAsync(s.Human, p.Id, new { verdict = "block" }), 409, ErrorCodes.InvalidTransition);
        (await s.AnswerAsync(s.Human, p.Id, new { verdict = "deny" })).EnsureSuccessStatusCode();
        await HttpAssert.ErrorAsync(await s.AnswerAsync(s.Lead, p.Id, new { verdict = "approve", reason = "x" }), 409, ErrorCodes.AlreadyAnswered);
        await HttpAssert.ErrorAsync(await s.App.Client.GetAsync(Api.P(Routes.Permissions, s.Pid)), 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task The_answer_link_of_the_board_blocks_but_does_not_read_or_ask()
    {
        await using var s = await SceneAsync();
        var access = await (await s.Human.PostJsonAsync(Api.P(Routes.BoardAccess, s.Pid), new BoardAccessRequest { Answer = true })).ReadAsync<BoardAccessDto>();
        var phone = s.App.ClientWithToken(access.AnswerToken!);
        var p = await s.CreateAsync();
        (await s.AnswerAsync(s.Lead, p.Id, new { verdict = "approve", reason = "needed" })).EnsureSuccessStatusCode();

        // Only from the board page of this server.
        await HttpAssert.ErrorAsync(await s.AnswerAsync(phone, p.Id, new { verdict = "block" }), 403, ErrorCodes.ForbiddenOrigin);
        phone.DefaultRequestHeaders.Add("Origin", "http://localhost");
        await HttpAssert.ErrorAsync(await phone.PostJsonAsync(Api.P(Routes.Permissions, s.Pid), Good), 401, ErrorCodes.Unauthorized);
        await HttpAssert.ErrorAsync(await phone.GetAsync(Api.P(Routes.Permissions, s.Pid)), 401, ErrorCodes.Unauthorized);
        var res = await s.AnswerAsync(phone, p.Id, new { verdict = "block", reason = "not now" });

        Assert.Equal(PermissionState.Blocked, (await res.ReadAsync<PermissionDto>()).State);
        Assert.Contains("not now", (await s.GetAsync(p.Id)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_board_link_reads_the_requests_and_answers_none()
    {
        await using var s = await SceneAsync();
        var access = await (await s.Human.PostAsync(Api.P(Routes.BoardAccess, s.Pid), null, TestContext.Current.CancellationToken)).ReadAsync<BoardAccessDto>();
        var board = s.App.ClientWithToken(access.Token);
        var p = await s.CreateAsync();

        Assert.Equal(p.Id, Assert.Single((await board.GetFromJsonAsync<List<PermissionDto>>(Api.P(Routes.Permissions, s.Pid), TeamJson.Options))!).Id);
        await HttpAssert.ErrorAsync(await s.AnswerAsync(board, p.Id, new { verdict = "approve" }), 401, ErrorCodes.Unauthorized);
    }

    [Fact]
    public async Task The_list_has_open_ones_only_unless_asked()
    {
        await using var s = await SceneAsync();
        var first = await s.CreateAsync();
        var second = await s.CreateAsync();
        var res = await s.Dev.PostAsync(Api.P(Routes.PermissionCancel, s.Pid, ("permissionId", first.Id)), null, TestContext.Current.CancellationToken);
        Assert.Equal(PermissionState.Denied, (await res.ReadAsync<PermissionDto>()).State);

        async Task<IEnumerable<string>> Ids(string query) =>
            (await s.Human.GetFromJsonAsync<List<PermissionDto>>(Api.P(Routes.Permissions, s.Pid) + query, TeamJson.Options))!.Select(p => p.Id);

        Assert.Equal([second.Id], await Ids(""));
        Assert.Equal([second.Id, first.Id], await Ids("?open=false"));
        Assert.Equal([second.Id], await Ids("?open=false&limit=1"));
    }

    [Fact]
    public async Task The_sweep_of_a_running_server_denies_what_nobody_waits_for()
    {
        await using var s = await SceneAsync();
        var p = await s.CreateAsync();

        s.Clock.Advance(TimeSpan.FromSeconds(31));

        List<PermissionDto> open = [p];
        for (var i = 0; i < 100 && open.Count > 0; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            open = (await s.Human.GetFromJsonAsync<List<PermissionDto>>(Api.P(Routes.Permissions, s.Pid), TeamJson.Options))!;
        }
        Assert.Empty(open);
        Assert.Contains("stopped waiting", (await s.GetAsync(p.Id)).Message, StringComparison.Ordinal);
    }
}
