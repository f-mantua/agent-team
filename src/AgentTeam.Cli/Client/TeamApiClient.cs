using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Client;

/// <summary>Client REST tipizzato sui DTO di AgentTeam.Contracts (contracts/rest-api.md).</summary>
public sealed class TeamApiClient : IDisposable
{
    private readonly HttpClient http;

    public TeamApiClient(HttpClient http, string serverUrl)
    {
        this.http = http;
        ServerUrl = serverUrl;
    }

    public string ServerUrl { get; }

    /// <summary>Client verso <paramref name="serverUrl"/>; con <paramref name="token"/> aggiunge l'header Bearer.</summary>
    public static TeamApiClient Create(CliEnvironment env, string serverUrl, string? token = null)
    {
        var url = serverUrl.TrimEnd('/');
        if (!Uri.TryCreate(url + "/", UriKind.Absolute, out var baseAddress) || baseAddress.Scheme is not ("http" or "https"))
        {
            throw new CliException(ErrorCodes.ValidationError, $"URL del server non valido: '{serverUrl}'.");
        }
        HttpClient client = env.HttpHandler is { } handler
            ? new HttpClient(handler, disposeHandler: false)
            : new HttpClient(new SocketsHttpHandler { ConnectTimeout = env.ConnectTimeout }, disposeHandler: true);
        client.BaseAddress = baseAddress;
        // Un long-poll dura al massimo MaxWaitPerCall: margine per la risposta.
        client.Timeout = env.MaxWaitPerCall + TimeSpan.FromSeconds(30);
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return new TeamApiClient(client, url);
    }

    public Task<HealthDto> HealthAsync(CancellationToken ct) => GetAsync<HealthDto>(Routes.Health, ct);

    public Task<List<ProjectDto>> ListProjectsAsync(CancellationToken ct) => GetAsync<List<ProjectDto>>(Routes.Projects, ct);

    public Task<InitProjectResponse> InitProjectAsync(InitProjectRequest request, CancellationToken ct) =>
        PostAsync<InitProjectResponse>(Routes.Projects, request, ct);

    public Task<JoinResponse> JoinAsync(string projectId, JoinRequest request, CancellationToken ct) =>
        PostAsync<JoinResponse>(P(Routes.Join, projectId), request, ct);

    public Task<List<AgentDto>> ListAgentsAsync(string projectId, string? team, CancellationToken ct) =>
        GetAsync<List<AgentDto>>(P(Routes.Agents, projectId) + (team is null ? "" : "?team=" + Uri.EscapeDataString(team)), ct);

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
        PostAsync<MessageDto>(P(Routes.Messages, projectId), request, ct);

    public Task<List<MessageDto>> InboxAsync(string projectId, bool unackedOnly, int limit, CancellationToken ct) =>
        GetAsync<List<MessageDto>>(P(Routes.Inbox, projectId) + $"?unackedOnly={(unackedOnly ? "true" : "false")}&limit={limit}", ct);

    /// <summary>Un long-poll: i messaggi non confermati, oppure null allo scadere (204).</summary>
    public async Task<List<MessageDto>?> WaitAsync(string projectId, int timeoutSeconds, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, P(Routes.InboxWait, projectId) + $"?timeoutSeconds={timeoutSeconds}");
        using var res = await SendAsync(req, ct);
        return res.StatusCode == HttpStatusCode.NoContent ? null : await ReadAsync<List<MessageDto>>(res, ct);
    }

    public Task AckAsync(string projectId, IReadOnlyList<string> ids, CancellationToken ct) =>
        PostAsync(P(Routes.MessagesAck, projectId), new AckRequest(ids), ct);

    public Task<List<MessageDto>> ThreadAsync(string projectId, string thread, CancellationToken ct) =>
        GetAsync<List<MessageDto>>(Routes.Fill(Routes.Thread, ("projectId", projectId), ("thread", thread)), ct);

    public void Dispose() => http.Dispose();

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
                    ?? throw new CliException(ErrorCodes.InternalError, "Risposta vuota dal server.");
            }
            catch (IOException ex)
            {
                // Connessione chiusa a metà risposta (es. server fermato).
                throw Unreachable(ex.Message);
            }
        }
    }

    /// <summary>Invia la richiesta; errori HTTP → <see cref="CliException"/> con il `code` di problem+json.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        HttpResponseMessage res;
        try
        {
            res = await http.SendAsync(req, ct);
        }
        catch (HttpRequestException ex)
        {
            throw Unreachable(ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Unreachable("timeout");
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
        $"Server non raggiungibile su {ServerUrl} ({reason}). Avvialo con `team serve`.");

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
        return new CliException(code, $"Il server ha risposto HTTP {status} {res.ReasonPhrase}.");
    }
}
