using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Cli.PullRequests;

/// <summary>
/// Reads pull requests through the user's signed-in `gh` (specs/011-task-pull-requests/contracts/pull-requests.md "Reading
/// GitHub"). What `gh` prints can contain anything, credentials included: only the fields needed leave this class, never
/// its text.
/// </summary>
/// <param name="gh">Runs `gh` with these arguments; null when it did not end in time.</param>
public sealed partial class GitHubReader(Func<IReadOnlyList<string>, CancellationToken, Task<ProgramResult?>> gh)
{
    public const int MaxAtOnce = 4;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The reader for the `gh` on PATH; null when there is none that can be run without a shell.</summary>
    public static GitHubReader? Find(CliEnvironment env)
    {
        if (ExecutableLocator.Find("gh", env.Variable("PATH"), env.Variable("PATHEXT")) is not { } path
            || ExecutableLocator.BatchLauncherProblem(path) is not null)
        {
            return null;
        }
        var variables = env.Variables.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value!);
        variables["GH_PROMPT_DISABLED"] = "1";
        variables["NO_COLOR"] = "1";
        // Debug output can contain credentials.
        variables["GH_DEBUG"] = "";
        return new GitHubReader((arguments, ct) => ProgramOutput.ReadAsync(path, arguments, variables, Timeout, ct));
    }

    /// <summary>A result for each pull request on github.com, or the first problem that stopped the reading.</summary>
    public async Task<PullRequestReportRequest> ReadAsync(IReadOnlyList<PullRequestDto> pullRequests, CancellationToken ct)
    {
        // The address is checked again here: its parts become arguments.
        var wanted = pullRequests.Select(p => (p.Id, Address: PullRequestAddress.Parse(p.Url))).Where(p => p.Address.Repository is not null).ToList();
        var results = new PullRequestResultDto[wanted.Count];
        var problems = new ConcurrentQueue<PullRequestCheckProblem>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxAtOnce, CancellationToken = stop.Token };
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, wanted.Count), options, async (i, token) =>
            {
                var (id, address) = wanted[i];
                var path = string.Create(CultureInfo.InvariantCulture, $"repos/{address.Repository}/pulls/{address.Number}");
                var (result, problem) = Understand(id, await gh(["api", "-i", "--hostname", "github.com", path], token));
                if (problem is { } p)
                {
                    problems.Enqueue(p);
                    await stop.CancelAsync();
                    return;
                }
                results[i] = result!;
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A problem stopped the others.
        }
        return problems.TryDequeue(out var first) ? new PullRequestReportRequest { Problem = first } : new PullRequestReportRequest { Results = results };
    }

    private static (PullRequestResultDto? Result, PullRequestCheckProblem? Problem) Understand(string id, ProgramResult? answer)
    {
        if (answer is null)
        {
            return (null, PullRequestCheckProblem.Unexpected);
        }
        if (StatusLine().Match(answer.Out) is not { Success: true } status)
        {
            return (null, WithoutAnswer(answer));
        }
        switch (status.Groups[1].Value)
        {
            case "404":
                return (new PullRequestResultDto { Id = id, State = PullRequestReading.NotFound }, null);
            case "401":
                return (null, PullRequestCheckProblem.SignedOut);
            case "200" when BodyOf(answer.Out) is { } body && Read(id, body) is { } result:
                return (result, null);
            default:
                return (null, PullRequestCheckProblem.Unexpected);
        }
    }

    /// <summary>`gh` stopped before GitHub answered: nobody is signed in (exit code 4, or it says how to), or no connection.</summary>
    private static PullRequestCheckProblem WithoutAnswer(ProgramResult answer) =>
        answer.ExitCode == 0 || answer.Out.Trim().Length > 0 ? PullRequestCheckProblem.Unexpected
        : answer.ExitCode == 4 || answer.Error.Contains("gh auth login", StringComparison.Ordinal) ? PullRequestCheckProblem.SignedOut
        : PullRequestCheckProblem.Unreachable;

    /// <summary>What follows the first empty line, unchanged: the text of a pull request may contain any character.</summary>
    private static string? BodyOf(string output) =>
        EndOfHeaders().Match(output) is { Success: true } end ? output[(end.Index + end.Length)..] : null;

    /// <summary>Null unless every field that is used has the form expected.</summary>
    private static PullRequestResultDto? Read(string id, string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var (state, draft, merged) = (root.GetProperty("state").GetString(), root.GetProperty("draft").GetBoolean(), root.GetProperty("merged").GetBoolean());
            if (merged)
            {
                // Only here: GitHub gives a commit for open pull requests too.
                var commit = root.GetProperty("merge_commit_sha").GetString();
                var at = root.GetProperty("merged_at").GetDateTimeOffset();
                return PullRequestResultDto.IsCommit(commit)
                    ? new PullRequestResultDto { Id = id, State = PullRequestReading.Merged, MergeCommit = commit, MergedAt = at } : null;
            }
            return state switch
            {
                "closed" => new PullRequestResultDto { Id = id, State = PullRequestReading.Closed },
                "open" => new PullRequestResultDto { Id = id, State = draft ? PullRequestReading.Draft : PullRequestReading.Open },
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\AHTTP/[0-9.]+ ([0-9]{3})\b")]
    private static partial Regex StatusLine();

    [GeneratedRegex(@"\r?\n\r?\n")]
    private static partial Regex EndOfHeaders();
}
