using System.Collections.Concurrent;
using AgentTeam.Cli.Client;
using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Console.Model;

/// <summary>
/// 006 T022: the text of a permission question (the body of the question message `team permit` sent), fetched with
/// the human token, escaped on one line, cached by id. Null while it cannot be fetched (server offline, no token):
/// asked again next time.
/// </summary>
public sealed class QuestionRequests(CliEnvironment env)
{
    private readonly ConcurrentDictionary<string, string> cache = new(StringComparer.Ordinal);
    private readonly CredentialStore credentials = new(env.DataDirectory);

    public async Task<string?> GetAsync(KnownProject project, string questionId, CancellationToken ct)
    {
        if (cache.TryGetValue(questionId, out var cached))
        {
            return cached;
        }
        if (credentials.Get(project.ProjectId, Identity.Human, project.Server) is not { } token)
        {
            return null;
        }
        try
        {
            using var api = TeamApiClient.Create(env, project.Server, token);
            var message = await api.GetMessageAsync(project.ProjectId, questionId, ct);
            return cache.GetOrAdd(questionId, ConsoleText.SafeOneLine(message.Body));
        }
        catch (CliException)
        {
            return null;
        }
    }
}
