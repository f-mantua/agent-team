using System.Text.Json;
using AgentTeam.Contracts;
using Microsoft.Playwright;

namespace AgentTeam.Board.Tests;

/// <summary>
/// The server's open questions and answer endpoint (007 T011/T013, be-dev) as a browser-level stub: `GET /questions/open`
/// returns <see cref="Questions"/>, `POST /questions/{id}/answer` is recorded in <see cref="Answers"/> and answered by
/// <see cref="OnAnswer"/> (default: 200 and the question leaves the list). Used until the real endpoints are merged.
/// </summary>
public sealed class QuestionStub
{
    public sealed record Answer(string QuestionId, string? Authorization, string? ContentType, string? Origin, string? Body);

    private readonly object _gate = new();
    private readonly List<object> _questions = [];

    public List<Answer> Answers { get; } = [];

    /// <summary>Called for every answer request; null = accept it.</summary>
    public Func<IRoute, Answer, Task<bool>>? OnAnswer { get; set; }

    public int OpenCalls { get; private set; }

    /// <summary>While set, `GET /questions/open` requests that start now wait for it before they are answered (a slow or stale server).</summary>
    public Task? Gate
    {
        get => _held;
        set
        {
            _held = value;
            CallsAtGate = OpenCalls;
        }
    }

    private Task? _held;

    /// <summary>The number of open-question requests seen when the gate was last set.</summary>
    public int CallsAtGate { get; private set; }

    public static object Question(string id, string from = "asker", string body = "Bash: npm test", bool permission = true,
        DateTimeOffset? expiresAt = null, DateTimeOffset? createdAt = null, string thread = "t-1") => new
        {
            question = new
            {
                id,
                projectId = "p",
                from = $"{from}@default",
                to = new[] { "human" },
                type = "question",
                thread,
                body,
                createdAt = createdAt ?? DateTimeOffset.UtcNow,
            },
            kind = permission ? "permission" : "question",
            expiresAt,
        };

    public void Set(params object[] questions)
    {
        lock (_gate)
        {
            _questions.Clear();
            _questions.AddRange(questions);
        }
    }

    public void Add(object question)
    {
        lock (_gate)
        {
            _questions.Add(question);
        }
    }

    public void Remove(string id)
    {
        lock (_gate)
        {
            _questions.RemoveAll(q => JsonSerializer.SerializeToElement(q, TeamJson.Options).GetProperty("question").GetProperty("id").GetString() == id);
        }
    }

    public async Task InstallAsync(IPage page)
    {
        await page.RouteAsync("**/questions/open", async route =>
        {
            object[] snapshot;
            lock (_gate)
            {
                OpenCalls++;
                snapshot = [.. _questions];
            }
            if (Gate is { } gate)
            {
                await gate;
            }
            await route.FulfillAsync(new RouteFulfillOptions
            {
                ContentType = "application/json",
                Body = JsonSerializer.Serialize(new { questions = snapshot }, TeamJson.Options),
            });
        });
        await page.RouteAsync("**/questions/*/answer", async route =>
        {
            var request = route.Request;
            var id = request.Url.Split('/')[^2];
            request.Headers.TryGetValue("authorization", out var authorization);
            request.Headers.TryGetValue("content-type", out var contentType);
            request.Headers.TryGetValue("origin", out var origin);
            var answer = new Answer(id, authorization, contentType, origin, request.PostData);
            lock (_gate)
            {
                Answers.Add(answer);
            }
            if (OnAnswer is not null && !await OnAnswer(route, answer))
            {
                return;
            }
            Remove(id);
            await route.FulfillAsync(new RouteFulfillOptions { Status = 200, ContentType = "application/json", Body = "{}" });
        });
    }

    /// <summary>Fulfils the request with an error body of the server's envelope.</summary>
    public static Task FailAsync(IRoute route, int status, string code, string message) =>
        route.FulfillAsync(new RouteFulfillOptions
        {
            Status = status,
            ContentType = "application/json",
            Body = JsonSerializer.Serialize(new { code, message }, TeamJson.Options),
        });
}
