using System.Net;
using System.Net.Http.Json;
using AgentTeam.Contracts;
using static Microsoft.Playwright.Assertions;

namespace AgentTeam.Board.Tests;

/// <summary>QA acceptance probes for specs/004 (T-36): real server on SQLite, movable clock, portrait Chromium.</summary>
public sealed class QaAcceptance004Tests(BoardFixture board) : IClassFixture<BoardFixture>
{
    private static string P(string route, string project, params (string, string)[] more) =>
        Routes.Fill(route, [("projectId", project), .. more]);

    private async Task<InvitationDto> InviteAsync(BoardProject p, string name, string team = "default")
    {
        using var human = board.Http(p.HumanToken);
        var res = await human.PostAsJsonAsync(P(NetworkRoutes.Invitations, p.Id), new InvitationRequest(name, "dev", team), TeamJson.Options);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<InvitationDto>(TeamJson.Options))!;
    }

    private async Task<HttpStatusCode> JoinAsync(string project, string name, string invitation, string? team = null)
    {
        using var http = board.Http();
        var res = await http.PostAsJsonAsync(P(Routes.Join, project),
            new JoinRequest { Name = name, Role = "dev", Team = team, Invitation = invitation, CliKind = CliKind.Claude }, TeamJson.Options);
        return res.StatusCode;
    }

    [Fact] // SC-003, edge case "An expired or mismatched invitation grants nothing"
    public async Task Expired_wrong_team_and_wrong_project_invitations_grant_nothing()
    {
        var a = await board.SeedProjectAsync("qa-invite-a");
        var b = await board.SeedProjectAsync("qa-invite-b");
        await new ProjectSeed(board, a).CreateTeamAsync("other");

        var invite = await InviteAsync(a, "alice");
        Assert.Equal(HttpStatusCode.Unauthorized, await JoinAsync(a.Id, "alice", invite.Invitation, "other"));
        Assert.Equal(HttpStatusCode.Unauthorized, await JoinAsync(b.Id, "alice", invite.Invitation));
        Assert.Equal(HttpStatusCode.OK, await JoinAsync(a.Id, "alice", invite.Invitation)); // refusals did not consume it
        Assert.Equal(HttpStatusCode.Unauthorized, await JoinAsync(a.Id, "alice", invite.Invitation)); // replay

        var late = await InviteAsync(a, "bob");
        board.Time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.Unauthorized, await JoinAsync(a.Id, "bob", late.Invitation));
    }

    [Fact] // US4.1, SC-004
    public async Task Third_stream_is_refused_while_an_independent_session_connects()
    {
        var p = await board.SeedProjectAsync("qa-streams");
        var second = await new ProjectSeed(board, p).AnswerAccessAsync();
        var url = P(Routes.EventsStream, p.Id);
        using var first = board.Http(p.BoardToken);
        using var other = board.Http(second.Token);
        using var s1 = await first.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        using var s2 = await first.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, s1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, s2.StatusCode);
        using var s3 = await first.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.TooManyRequests, s3.StatusCode);
        Assert.NotNull(s3.Headers.RetryAfter);
        using var independent = await other.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, independent.StatusCode);
    }

    [Fact] // contracts/network.md: GET /sessions → [{id, scope, expiresAt, revokedAt}]
    public async Task A_revoked_session_is_listed_with_revokedAt()
    {
        var p = await board.SeedProjectAsync("qa-revoked");
        var access = await new ProjectSeed(board, p).AnswerAccessAsync();
        using var human = board.Http(p.HumanToken);
        Assert.Equal(HttpStatusCode.NoContent,
            (await human.DeleteAsync(P(NetworkRoutes.Session, p.Id, ("sessionId", access.SessionId!)))).StatusCode);
        var list = await human.GetFromJsonAsync<SessionDto[]>(P(NetworkRoutes.Sessions, p.Id), TeamJson.Options);
        var revoked = list!.SingleOrDefault(s => s.Id == access.SessionId);
        Assert.True(revoked is not null, "The revoked session is missing from the list.");
        Assert.NotNull(revoked.RevokedAt);
    }

    [Theory] // US1.1, US1.2, SC-001 (without the physical phone)
    [InlineData(360)]
    [InlineData(390)]
    public async Task Portrait_answer_link_delivers_one_decision_and_read_link_has_no_controls(int width)
    {
        var p = await board.SeedProjectAsync("qa-phone-" + width);
        var seed = new ProjectSeed(board, p);
        var alice = await seed.JoinAsync("alice");
        var question = await seed.AskHumanAsync(alice, "May I run " + new string('z', 120) + " ?",
            expiresIn: TimeSpan.FromHours(1)); // another test in this class moves the shared clock forward
        var access = await seed.AnswerAccessAsync();

        var reader = await board.NewPageAsync();
        await reader.SetViewportSizeAsync(width, 800);
        await reader.GotoAsync(p.AccessUrl);
        await reader.GetByTestId("nav-questions").ClickAsync();
        await Expect(reader.GetByTestId($"question-{question.Id}")).ToBeVisibleAsync();
        await Expect(reader.GetByTestId($"question-{question.Id}").GetByTestId("q-yes")).ToHaveCountAsync(0);

        var phone = await board.NewPageAsync();
        await phone.SetViewportSizeAsync(width, 800);
        await phone.GotoAsync(access.Url);
        await phone.GetByTestId("nav-questions").ClickAsync();
        var yes = phone.GetByTestId($"question-{question.Id}").GetByTestId("q-yes");
        await Expect(yes).ToBeVisibleAsync();
        Assert.True(await phone.EvaluateAsync<bool>("document.documentElement.scrollWidth <= innerWidth"));
        await yes.EvaluateAsync("button => { button.click(); button.click(); }");

        await Expect(phone.GetByTestId("questions-empty")).ToBeVisibleAsync();
        await Expect(reader.GetByTestId("questions-empty")).ToBeVisibleAsync(new() { Timeout = 2000 });
        var answer = Assert.Single(await seed.InboxAsync(alice));
        Assert.Equal(MessageType.Answer, answer.Type);
        Assert.Equal("yes", answer.Body, ignoreCase: true);
    }
}
