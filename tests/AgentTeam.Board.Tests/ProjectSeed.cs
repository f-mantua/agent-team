using System.Net.Http.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Board.Tests;

/// <summary>
/// REST helpers that put a seeded project in the state a browser test needs (agents, tasks, messages, reservations),
/// acting as the given agent's token. The page under test is never used for seeding.
/// </summary>
public sealed class ProjectSeed(BoardFixture board, BoardProject project)
{
    private string P(string route, params (string Name, string Value)[] values) =>
        Routes.Fill(route, [("projectId", project.Id), .. values]);

    public string Human => project.HumanToken;

    public async Task CreateTeamAsync(string name, string? lead = null)
    {
        using var http = board.Http(Human);
        var res = await http.PostAsJsonAsync(P(Routes.Teams), new CreateTeamRequest { Name = name, Lead = lead }, TeamJson.Options);
        await EnsureAsync(res);
    }

    public async Task SetLeadAsync(string team, string lead)
    {
        using var http = board.Http(Human);
        var res = await http.PutAsJsonAsync(P(Routes.TeamLead, ("team", team)), new SetTeamLeadRequest(lead), TeamJson.Options);
        await EnsureAsync(res);
    }

    /// <summary>Joins an agent and returns its token.</summary>
    public async Task<string> JoinAsync(string name, string role = Roles.Dev, string? team = null, CliKind cliKind = CliKind.Claude)
    {
        using var human = board.Http(Human);
        var issued = await human.PostAsJsonAsync(P(NetworkRoutes.Invitations), new InvitationRequest(name, role, team ?? "default"));
        await EnsureAsync(issued);
        var invitation = (await issued.Content.ReadFromJsonAsync<InvitationDto>())!.Invitation;
        using var http = board.Http();
        var res = await http.PostAsJsonAsync(P(Routes.Join),
            new JoinRequest { Name = name, Invitation = invitation, Role = role, Team = team, CliKind = cliKind }, TeamJson.Options);
        await EnsureAsync(res);
        return (await res.Content.ReadFromJsonAsync<JoinResponse>(TeamJson.Options))!.Token;
    }

    public async Task SetBusyAsync(string token)
    {
        using var http = board.Http(token);
        var res = await http.PutAsJsonAsync(P(Routes.MeStatus), new SetStatusRequest(AgentStatus.Busy), TeamJson.Options);
        await EnsureAsync(res);
    }

    public async Task<TaskDto> CreateTaskAsync(string title, string? assignee = null, string? team = null,
        IReadOnlyList<string>? dependsOn = null, string? description = null, string? token = null)
    {
        using var http = board.Http(token ?? Human);
        var res = await http.PostAsJsonAsync(P(Routes.Tasks),
            new CreateTaskRequest { Title = title, Assignee = assignee, Team = team, DependsOn = dependsOn, Description = description },
            TeamJson.Options);
        return await ReadAsync<TaskDto>(res);
    }

    public async Task<TaskDto> ClaimAsync(string token, string task)
    {
        using var http = board.Http(token);
        var res = await http.PostAsJsonAsync(P(Routes.TaskClaim, ("taskId", task)), new ClaimTaskRequest(), TeamJson.Options);
        return await ReadAsync<TaskDto>(res);
    }

    public async Task<TaskDto> SetStatusAsync(string token, string task, TaskState status, string? reason = null)
    {
        using var http = board.Http(token);
        var res = await http.PostAsJsonAsync(P(Routes.TaskStatus, ("taskId", task)),
            new UpdateTaskStatusRequest { Status = status, Reason = reason }, TeamJson.Options);
        return await ReadAsync<TaskDto>(res);
    }

    /// <summary>todo|doing → doing → review → done, as the assignee.</summary>
    public async Task<TaskDto> FinishAsync(string token, string task)
    {
        await SetStatusAsync(token, task, TaskState.Doing);
        await SetStatusAsync(token, task, TaskState.Review);
        return await SetStatusAsync(token, task, TaskState.Done);
    }

    public async Task<MessageDto> SendAsync(string token, string[] to, MessageType type, string body, string? thread = null,
        IReadOnlyList<RefDto>? refs = null, Priority? priority = null)
    {
        using var http = board.Http(token);
        var res = await http.PostAsJsonAsync(P(Routes.Messages),
            new SendMessageRequest { To = to, Type = type, Body = body, Thread = thread, Refs = refs, Priority = priority },
            TeamJson.Options);
        return await ReadAsync<MessageDto>(res);
    }

    /// <summary>A board link with an answer link, as `team board --web --answer` makes it (the real server's tokens).</summary>
    public async Task<BoardAccessDto> AnswerAccessAsync(int? hours = null)
    {
        using var http = board.Http(Human);
        var res = await http.PostAsJsonAsync(P(Routes.BoardAccess), new BoardAccessRequest { Answer = true, AnswerHours = hours }, TeamJson.Options);
        return await ReadAsync<BoardAccessDto>(res);
    }

    public async Task RevokeAccessAsync()
    {
        using var http = board.Http(Human);
        await EnsureAsync(await http.DeleteAsync(P(Routes.BoardAccess)));
    }

    /// <summary>A question to the human like `team permit` asks it (thread perm-…, expiry) or an agent's own question.</summary>
    public async Task<MessageDto> AskHumanAsync(string token, string body, bool permission = true, TimeSpan? expiresIn = null)
    {
        using var http = board.Http(token);
        var res = await http.PostAsJsonAsync(P(Routes.Messages), new SendMessageRequest
        {
            To = ["human"],
            Type = MessageType.Question,
            Body = body,
            Thread = permission ? "perm-" + Guid.NewGuid().ToString("N")[..8] : null,
            ExpiresAt = permission ? board.Time.GetUtcNow() + (expiresIn ?? TimeSpan.FromMinutes(10)) : null,
        }, TeamJson.Options);
        return await ReadAsync<MessageDto>(res);
    }

    /// <summary>The human's answer through the REST endpoint (session token, not the page).</summary>
    public async Task<HttpResponseMessage> AnswerAsHumanAsync(string questionId, string body)
    {
        using var http = board.Http(Human);
        return await http.PostAsJsonAsync(P(Routes.QuestionAnswer, ("questionId", questionId)), new AnswerRequest { Body = body }, TeamJson.Options);
    }

    /// <summary>What a runner uploads: the agent's own token posts lines and turns.</summary>
    public async Task UploadRunnerLogAsync(string token, string agent, DateTimeOffset runnerStartedAt,
        IReadOnlyList<RunnerLogLineDto>? lines = null, IReadOnlyList<RunnerTurnDto>? turns = null, int gap = 0)
    {
        using var http = board.Http(token);
        var res = await http.PostAsJsonAsync(P(Routes.RunnerLog, ("name", agent)),
            new RunnerLogUploadRequest { RunnerStartedAt = runnerStartedAt, Lines = lines ?? [], Turns = turns ?? [], Gap = gap }, TeamJson.Options);
        await EnsureAsync(res);
    }

    public async Task<ReservationDto> ReserveAsync(string token, params string[] patterns)
    {
        using var http = board.Http(token);
        var res = await http.PostAsJsonAsync(P(Routes.Reservations), new { patterns }, TeamJson.Options);
        return await ReadAsync<ReservationDto>(res);
    }

    public async Task<TaskCommentDto> CommentAsync(string token, string task, string body)
    {
        using var http = board.Http(token);
        var res = await http.PostAsJsonAsync(P(Routes.TaskComments, ("taskId", task)), new AddCommentRequest { Body = body }, TeamJson.Options);
        return await ReadAsync<TaskCommentDto>(res);
    }

    /// <summary>The agent's unacknowledged inbox (does not ack).</summary>
    public async Task<IReadOnlyList<MessageDto>> InboxAsync(string token)
    {
        using var http = board.Http(token);
        var res = await http.GetAsync(P(Routes.Inbox) + "?unackedOnly=true");
        return await ReadAsync<List<MessageDto>>(res);
    }

    /// <summary>Starts a long-poll wait as the agent (status becomes waiting while it runs). Not awaited by callers.</summary>
    public async Task WaitAsync(string token, int timeoutSeconds = 60)
    {
        using var http = board.Http(token);
        http.Timeout = TimeSpan.FromSeconds(timeoutSeconds + 30);
        try
        {
            using var _ = await http.GetAsync(P(Routes.InboxWait) + $"?timeoutSeconds={timeoutSeconds}");
        }
        catch (HttpRequestException)
        {
            // Server stopped at the end of the test class.
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage res)
    {
        await EnsureAsync(res);
        return (await res.Content.ReadFromJsonAsync<T>(TeamJson.Options))!;
    }

    private static async Task EnsureAsync(HttpResponseMessage res)
    {
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"{res.RequestMessage?.Method} {res.RequestMessage?.RequestUri} → {(int)res.StatusCode}: {await res.Content.ReadAsStringAsync()}");
        }
    }
}
