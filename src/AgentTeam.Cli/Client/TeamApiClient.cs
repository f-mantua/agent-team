using AgentTeam.Cli.Config;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Client;

/// <summary>Typed REST client over the AgentTeam.Contracts DTOs (contracts/rest-api.md).</summary>
public sealed class TeamApiClient : IDisposable
{
    private readonly HttpClient http;

    public TeamApiClient(HttpClient http, string serverUrl)
    {
        this.http = http;
        ServerUrl = serverUrl;
    }

    public string ServerUrl { get; }

    /// <summary>Client for <paramref name="serverUrl"/>; with <paramref name="token"/> it adds the Bearer header.</summary>
    public static TeamApiClient Create(CliEnvironment env, string serverUrl, string? token = null, bool streaming = false, string? pinnedPem = null)
    {
        var url = serverUrl.TrimEnd('/');
        if (!Uri.TryCreate(url + "/", UriKind.Absolute, out var baseAddress) || baseAddress.Scheme is not ("http" or "https"))
        {
            throw new CliException(ErrorCodes.ValidationError, $"Invalid server URL: '{serverUrl}'.");
        }
        HttpClient client = env.HttpHandler is { } handler
            ? new HttpClient(handler, disposeHandler: false)
            : new HttpClient(Transport(env, baseAddress, pinnedPem), disposeHandler: true);
        client.BaseAddress = baseAddress;
        // A long-poll lasts at most MaxWaitPerCall: margin for the response.
        client.Timeout = streaming ? Timeout.InfiniteTimeSpan
            : Max(env.MaxWaitPerCall, env.MaxAskPerCall) + TimeSpan.FromSeconds(30);
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return new TeamApiClient(client, url);
    }

    private static SocketsHttpHandler Transport(CliEnvironment env, Uri origin, string? pinnedPem)
    {
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = env.ConnectTimeout };
        // A runner can outlive a renewal. Re-read the same trust source on every new TLS
        // connection, never falling back to another source if a pin disappears.
        Func<string?>? readPin = null;
        if (pinnedPem != null)
            readPin = () => pinnedPem;
        else if (ComposeOwner.Read(env.DataDirectory, origin) != null)
            readPin = () => ComposeOwner.Read(env.DataDirectory, origin)?.Certificate;
        else if (origin.Scheme == "https" && origin.Host == "127.0.0.1")
        {
            var certPath = Path.Combine(env.DataDirectory, "server.crt");
            var binding = Path.Combine(env.DataDirectory, "admin.origin");
            bool Bound() => File.Exists(binding) && File.ReadAllText(binding).Trim() == origin.GetLeftPart(UriPartial.Authority);
            if (File.Exists(certPath) && Bound())
                readPin = () => Bound() ? File.ReadAllText(certPath) : null;
        }
        if (readPin != null)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            {
                if (certificate is not System.Security.Cryptography.X509Certificates.X509Certificate2 peer ||
                    (errors & ~System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors) != 0 ||
                    peer.NotBefore.ToUniversalTime() > DateTime.UtcNow || peer.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
                    return false;
                try
                {
                    if (readPin() is not { } pem) return false;
                    using var pin = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(pem);
                    return peer.RawDataMemory.Span.SequenceEqual(pin.RawDataMemory.Span);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.Cryptography.CryptographicException)
                {
                    return false;
                }
            };
        }
        return handler;
    }

    public Task<HealthDto> HealthAsync(CancellationToken ct) => GetAsync<HealthDto>(Routes.Health, ct);

    public Task<List<ProjectDto>> ListProjectsAsync(CancellationToken ct) => GetAsync<List<ProjectDto>>(Routes.Projects, ct);

    public Task<InitProjectResponse> InitProjectAsync(InitProjectRequest request, CancellationToken ct) =>
        PostAsync<InitProjectResponse>(Routes.Projects, request, ct);

    public Task<SessionDto[]> SessionsAsync(string project, CancellationToken ct) =>
        GetAsync<SessionDto[]>(P(NetworkRoutes.Sessions, project), ct);

    public Task<RenewalDto> RenewAsync(string? project, CancellationToken ct) =>
        PostAsync<RenewalDto>(project == null ? NetworkRoutes.AdminRenew : P(NetworkRoutes.Renew, project), new { }, ct);

    public async Task RevokeAsync(string project, string id, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete,
            Routes.Fill(NetworkRoutes.Session, ("projectId",project), ("sessionId",id)));
        (await SendAsync(request, ct)).Dispose();
    }

    public Task<InvitationDto> InviteAsync(string projectId, InvitationRequest request, CancellationToken ct) =>
        PostAsync<InvitationDto>(P(NetworkRoutes.Invitations, projectId), request, ct);

    public Task<JoinResponse> JoinAsync(string projectId, JoinRequest request, CancellationToken ct) =>
        PostAsync<JoinResponse>(P(Routes.Join, projectId), request, ct);

    public Task<List<AgentDto>> ListAgentsAsync(string projectId, string? team, CancellationToken ct) =>
        GetAsync<List<AgentDto>>(P(Routes.Agents, projectId) + (team is null ? "" : "?team=" + Uri.EscapeDataString(team)), ct);

    /// <summary>The agent itself; like any authenticated call, a sign of life for the server.</summary>
    public Task<AgentDto> MeAsync(string projectId, CancellationToken ct) => GetAsync<AgentDto>(P(Routes.Me, projectId), ct);

    public async Task<AgentDto> SetStatusAsync(string projectId, AgentStatus status, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, P(Routes.MeStatus, projectId))
        {
            Content = JsonContent.Create(new SetStatusRequest(status), options: TeamJson.Options),
        };
        return await ReadAsync<AgentDto>(await SendAsync(req, ct), ct);
    }

    public Task LeaveAsync(string projectId, CancellationToken ct) => PostAsync(P(Routes.MeLeave, projectId), null, ct);

    public Task<List<TeamDto>> ListTeamsAsync(string projectId, CancellationToken ct) =>
        GetAsync<List<TeamDto>>(P(Routes.Teams, projectId), ct);

    public Task<TeamDto> CreateTeamAsync(string projectId, CreateTeamRequest request, CancellationToken ct) =>
        PostAsync<TeamDto>(P(Routes.Teams, projectId), request, ct);

    public Task<MessageDto> SendAsync(string projectId, SendMessageRequest request, CancellationToken ct) =>
        PostAsync<MessageDto>(P(Routes.Messages, projectId) + (request.NoWake == true ? "/quiet" : ""), request, ct);

    public Task<List<MessageDto>> InboxAsync(string projectId, bool unackedOnly, int limit, CancellationToken ct, bool ack = false, bool managed = false) =>
        GetAsync<List<MessageDto>>(P(Routes.Inbox, projectId) + $"?unackedOnly={(unackedOnly ? "true" : "false")}&limit={limit}" + (ack ? "&ack=true" : "") + (managed ? "&managed=true" : ""), ct);

    /// <summary>One long-poll: the unacknowledged messages, or null on timeout (204).</summary>
    public async Task<List<MessageDto>?> WaitAsync(string projectId, int timeoutSeconds, CancellationToken ct, bool managed = false)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, P(Routes.InboxWait, projectId) + $"?timeoutSeconds={timeoutSeconds}" + (managed ? "&managed=true" : ""));
        using var res = await SendAsync(req, ct);
        return res.StatusCode == HttpStatusCode.NoContent ? null : await ReadAsync<List<MessageDto>>(res, ct);
    }

    public Task AckAsync(string projectId, IReadOnlyList<string> ids, CancellationToken ct) =>
        PostAsync(P(Routes.MessagesAck, projectId), new AckRequest(ids), ct);

    /// <summary>The thread; with <paramref name="replyTo"/>, only its replies to that message (server 0.3).</summary>
    public Task<List<MessageDto>> ThreadAsync(string projectId, string thread, CancellationToken ct, string? replyTo = null) =>
        GetAsync<List<MessageDto>>(Routes.Fill(Routes.Thread, ("projectId", projectId), ("thread", thread))
            + (replyTo is null ? "" : "?replyTo=" + Uri.EscapeDataString(replyTo)), ct);

    // 010: permission requests.

    public Task<PermissionDto> CreatePermissionAsync(string projectId, CreatePermissionRequest request, CancellationToken ct) =>
        PostAsync<PermissionDto>(P(Routes.Permissions, projectId), request, ct);

    public Task<List<PermissionDto>> PermissionsAsync(string projectId, bool open, CancellationToken ct) =>
        GetAsync<List<PermissionDto>>(P(Routes.Permissions, projectId) + $"?open={(open ? "true" : "false")}", ct);

    /// <summary>The newest <paramref name="limit"/> (≤ 200) requests, open and closed, newest first.</summary>
    public Task<List<PermissionDto>> RecentPermissionsAsync(string projectId, int limit, CancellationToken ct) =>
        GetAsync<List<PermissionDto>>(P(Routes.Permissions, projectId) + "?open=false&limit="
            + limit.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);

    /// <summary>One request. From the agent that made it, this is also the poll that keeps it alive.</summary>
    public Task<PermissionDto> PermissionAsync(string projectId, string id, CancellationToken ct) =>
        GetAsync<PermissionDto>(Routes.Fill(Routes.Permission, ("projectId", projectId), ("permissionId", id)), ct);

    public Task<PermissionDto> AnswerPermissionAsync(string projectId, string id, PermissionVerdict verdict, string? reason, CancellationToken ct) =>
        PostAsync<PermissionDto>(Routes.Fill(Routes.PermissionAnswer, ("projectId", projectId), ("permissionId", id)),
            new AnswerPermissionRequest { Verdict = verdict, Reason = reason }, ct);

    public Task<PermissionDto> CancelPermissionAsync(string projectId, string id, CancellationToken ct) =>
        PostAsync<PermissionDto>(Routes.Fill(Routes.PermissionCancel, ("projectId", projectId), ("permissionId", id)), new { }, ct);

    public async Task<TeamDto> SetTeamLeadAsync(string projectId, string team, string? lead, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, Routes.Fill(Routes.TeamLead, ("projectId", projectId), ("team", team)))
        {
            Content = JsonContent.Create(new SetTeamLeadRequest(lead), options: TeamJson.Options),
        };
        return await ReadAsync<TeamDto>(await SendAsync(req, ct), ct);
    }

    /// <summary>GET board/view: board, agents and teams in one read (006 console snapshot, human token).</summary>
    public Task<BoardViewDto> GetBoardViewAsync(string projectId, CancellationToken ct) =>
        GetAsync<BoardViewDto>(P(Routes.BoardView, projectId), ct);

    /// <summary>GET messages: the human's feed of the project, the newest <paramref name="limit"/> (≤ 200), oldest first.</summary>
    public async Task<List<MessageDto>> GetFeedAsync(string projectId, int limit, CancellationToken ct)
    {
        var page = await GetAsync<List<MessageDto>>(
            P(Routes.Messages, projectId) + "?limit=" + limit.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
        return [.. page.OrderBy(m => m.Id, StringComparer.Ordinal)];
    }

    public Task<MessageDto> GetMessageAsync(string projectId, string messageId, CancellationToken ct) =>
        GetAsync<MessageDto>(Routes.Fill(Routes.Message, ("projectId", projectId), ("messageId", messageId)), ct);

    /// <summary>One POST questions call: 200 with the answer, 202 with only the question if the timeout expires.</summary>
    public Task<AskResponse> AskAsync(string projectId, AskRequest request, CancellationToken ct) =>
        PostAsync<AskResponse>(P(Routes.Questions, projectId), request, ct);

    // ---------- task board ----------

    public Task<List<TaskDto>> ListTasksAsync(string projectId, TaskState? status, bool mine, CancellationToken ct)
    {
        var query = new List<string>();
        if (status is { } s)
        {
            query.Add("status=" + Output.Printer.Lower(s));
        }
        if (mine)
        {
            query.Add("mine=true");
        }
        return GetAsync<List<TaskDto>>(P(Routes.Tasks, projectId) + (query.Count > 0 ? "?" + string.Join("&", query) : ""), ct);
    }

    public Task<TaskDto> CreateTaskAsync(string projectId, CreateTaskRequest request, CancellationToken ct) =>
        PostAsync<TaskDto>(P(Routes.Tasks, projectId), request, ct);

    public Task<TaskDto> GetTaskAsync(string projectId, string task, CancellationToken ct) =>
        GetAsync<TaskDto>(T(Routes.Task, projectId, task), ct);

    public Task<TaskDto> ClaimTaskAsync(string projectId, string task, CancellationToken ct) =>
        PostAsync<TaskDto>(T(Routes.TaskClaim, projectId, task), new ClaimTaskRequest(), ct);

    public Task<TaskDto> AssignTaskAsync(string projectId, string task, string assignee, CancellationToken ct) =>
        PostAsync<TaskDto>(T(Routes.TaskAssign, projectId, task), new AssignTaskRequest(assignee), ct);

    public Task<TaskDto> MoveTaskAsync(string projectId, string task, UpdateTaskStatusRequest request, CancellationToken ct) =>
        PostAsync<TaskDto>(T(Routes.TaskStatus, projectId, task), request, ct);

    public Task<TaskCommentDto> AddCommentAsync(string projectId, string task, string body, CancellationToken ct) =>
        PostAsync<TaskCommentDto>(T(Routes.TaskComments, projectId, task), new AddCommentRequest { Body = body }, ct);

    public Task<List<TaskCommentDto>> ListCommentsAsync(string projectId, string task, CancellationToken ct) =>
        GetAsync<List<TaskCommentDto>>(T(Routes.TaskComments, projectId, task), ct);

    // ---------- runner log (007) ----------

    /// <summary>The runner's batch of log lines and turns (the agent's own token). 202 on success.</summary>
    public Task<UsagePolicy> PolicyAsync(string project, string agent, CancellationToken ct) =>
        GetAsync<UsagePolicy>(C(Routes.Agents + "/{name}/usage-policy", project, agent), ct);

    public async Task<UsagePolicy> SetPolicyAsync(string project, string agent, UsagePolicy policy, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, C(Routes.Agents + "/{name}/usage-policy", project, agent))
        {
            Content = JsonContent.Create(policy, options: TeamJson.Options)
        };
        return await ReadAsync<UsagePolicy>(await SendAsync(req, ct), ct);
    }

    public async Task ClearClaudeLimitAsync(string project, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, P(Routes.Usage, project) + "/claude-limit");
        (await SendAsync(req, ct)).Dispose();
    }

    public Task<UsageSnapshot> UsageAsync(string project, CancellationToken ct) =>
        GetAsync<UsageSnapshot>(P(Routes.Usage, project), ct);

    public Task<Admission> StartAttemptAsync(string project, string agent, string id, AttemptStart request, CancellationToken ct) =>
        PostAsync<Admission>(C(Routes.Agents + "/{name}", project, agent) + $"/attempts/{id}/start", request, ct);

    public Task<UsageSummary> FinishAttemptAsync(string project, string agent, string id, AttemptFinish request, CancellationToken ct) =>
        PostAsync<UsageSummary>(C(Routes.Agents + "/{name}", project, agent) + $"/attempts/{id}/finish", request, ct);

    /// <summary>Retires an attempt the runner never launched, without charging it (idempotent).</summary>
    public Task CancelAttemptAsync(string project, string agent, string id, AttemptStart request, CancellationToken ct) =>
        PostAsync(C(Routes.Agents + "/{name}", project, agent) + $"/attempts/{id}/cancel", request, ct);

    /// <summary>The runner rotated its session: the server drops the retired session's context from every view.</summary>
    public Task RetireContextAsync(string project, string agent, CancellationToken ct) =>
        PostAsync(C(Routes.Agents + "/{name}", project, agent) + "/usage-context/retire", null, ct);

    public Task<RunnerLogUploadResponse> UploadRunnerLogAsync(string projectId, string agent, RunnerLogUploadRequest request, CancellationToken ct) =>
        PostAsync<RunnerLogUploadResponse>(C(Routes.RunnerLog, projectId, agent), request, ct);

    // ---------- web board ----------

    public async Task<BoardAccessDto> CreateBoardAccessAsync(string projectId, CancellationToken ct, BoardAccessRequest? request = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, P(Routes.BoardAccess, projectId));
        if (request is not null)
        {
            req.Content = System.Net.Http.Json.JsonContent.Create(request, options: TeamJson.Options);
        }
        return await ReadAsync<BoardAccessDto>(await SendAsync(req, ct), ct);
    }

    public async Task RevokeBoardAccessAsync(string projectId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, P(Routes.BoardAccess, projectId));
        (await SendAsync(req, ct)).Dispose();
    }

    // ---------- contracts ----------

    public Task<ContractVersionDto> PublishContractAsync(string projectId, string name, PublishContractRequest request, CancellationToken ct) =>
        PostAsync<ContractVersionDto>(C(Routes.ContractVersions, projectId, name), request, ct);

    public Task<ContractVersionDto> GetContractAsync(string projectId, string name, int? version, CancellationToken ct) =>
        GetAsync<ContractVersionDto>(C(Routes.Contract, projectId, name) + (version is { } v ? $"?version={v}" : ""), ct);

    public Task<List<ContractDto>> ListContractsAsync(string projectId, CancellationToken ct) =>
        GetAsync<List<ContractDto>>(P(Routes.Contracts, projectId), ct);

    public Task SubscribeContractAsync(string projectId, string name, CancellationToken ct) =>
        PostAsync(C(Routes.ContractSubscribe, projectId, name), null, ct);

    // ---------- reservations ----------

    public Task<ReservationDto> ReserveAsync(string projectId, ReserveFilesRequest request, CancellationToken ct) =>
        PostAsync<ReservationDto>(P(Routes.Reservations, projectId), request, ct);

    public Task<List<ReservationDto>> ListReservationsAsync(string projectId, CancellationToken ct) =>
        GetAsync<List<ReservationDto>>(P(Routes.Reservations, projectId), ct);

    public async Task ReleaseAsync(string projectId, string reservationId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete,
            Routes.Fill(Routes.Reservation, ("projectId", projectId), ("reservationId", reservationId)));
        (await SendAsync(req, ct)).Dispose();
    }

    // ---------- events (SSE) ----------

    /// <summary>
    /// Reads the SSE event stream. <paramref name="onConnected"/> is called as soon as the server accepts the connection.
    /// A dropped connection ends with <see cref="CliException"/> server_unreachable.
    /// </summary>
    public async IAsyncEnumerable<EventDto> StreamEventsAsync(string projectId, string query, string? lastEventId, Action onConnected,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, P(Routes.EventsStream, projectId) + query);
        req.Headers.Accept.ParseAdd("text/event-stream");
        if (lastEventId is not null)
        {
            req.Headers.Add("Last-Event-ID", lastEventId);
        }
        using var res = await SendAsync(req, ct, HttpCompletionOption.ResponseHeadersRead);
        onConnected();
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(ct));
        string? data = null;
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct);
            }
            catch (IOException ex)
            {
                throw Unreachable(ex.Message);
            }
            if (line is null)
            {
                throw Unreachable("stream closed by the server");
            }
            if (line.Length == 0)
            {
                if (data is not null)
                {
                    yield return JsonSerializer.Deserialize<EventDto>(data, TeamJson.Options)
                        ?? throw new CliException(ErrorCodes.InternalError, "Empty event in the stream.");
                }
                data = null;
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var chunk = line[5..].TrimStart(' ');
                data = data is null ? chunk : data + "\n" + chunk;
            }
        }
    }

    public void Dispose() => http.Dispose();

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static string T(string template, string projectId, string task) =>
        Routes.Fill(template, ("projectId", projectId), ("taskId", task));

    private static string C(string template, string projectId, string name) =>
        Routes.Fill(template, ("projectId", projectId), ("name", name));

    private static string P(string template, string projectId) => Routes.Fill(template, ("projectId", projectId));

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        return await ReadAsync<T>(await SendAsync(req, ct), ct);
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: TeamJson.Options) };
        return await ReadAsync<T>(await SendAsync(req, ct), ct);
    }

    private async Task PostAsync(string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = body is null ? null : JsonContent.Create(body, options: TeamJson.Options),
        };
        (await SendAsync(req, ct)).Dispose();
    }

    private async Task<T> ReadAsync<T>(HttpResponseMessage res, CancellationToken ct)
    {
        using (res)
        {
            try
            {
                return await res.Content.ReadFromJsonAsync<T>(TeamJson.Options, ct)
                    ?? throw new CliException(ErrorCodes.InternalError, "Empty response from the server.");
            }
            catch (IOException ex)
            {
                // Connection closed mid-response (e.g. server stopped).
                throw Unreachable(ex.Message);
            }
        }
    }

    /// <summary>Sends the request; HTTP errors → <see cref="CliException"/> with the problem+json `code`.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(req, completion, ct);
        }
        catch (HttpRequestException ex)
        {
            throw Unreachable(ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Unreachable("timeout");
        }

        if (res.StatusCode == HttpStatusCode.NotFound && req.RequestUri?.AbsolutePath == Routes.Health)
        {
            res.Dispose();
            throw new CliException(ErrorCodes.ServerUnreachable, $"No protocol v2 health endpoint at {ServerUrl}. This may be an older server.");
        }
        if (res.IsSuccessStatusCode)
        {
            return res;
        }
        using (res)
        {
            throw await ToExceptionAsync(res, ct);
        }
    }

    private CliException Unreachable(string reason) => new(ErrorCodes.ServerUnreachable,
        $"Server unreachable at {ServerUrl} ({reason}). {StartHint}");

    /// <summary>How to start a server; agents read it too, so it says where never to start one.</summary>
    public const string StartHint =
        "Start it with Docker (docker compose up -d) or with `team serve` in a terminal of its own; never inside an agent session.";

    private static async Task<CliException> ToExceptionAsync(HttpResponseMessage res, CancellationToken ct)
    {
        var status = (int)res.StatusCode;
        try
        {
            var error = await res.Content.ReadFromJsonAsync<TeamErrorDto>(TeamJson.Options, ct);
            if (error is { Code.Length: > 0 })
            {
                return new CliException(error.Code, error.Message, error.Details);
            }
        }
        catch (JsonException)
        {
        }
        catch (NotSupportedException)
        {
        }
        var code = status switch
        {
            401 => ErrorCodes.Unauthorized,
            413 => ErrorCodes.MessageTooLarge,
            >= 400 and < 500 => ErrorCodes.ValidationError,
            _ => ErrorCodes.InternalError,
        };
        return new CliException(code, $"The server responded HTTP {status} {res.ReasonPhrase}.", new() { ["status"] = status });
    }
}
