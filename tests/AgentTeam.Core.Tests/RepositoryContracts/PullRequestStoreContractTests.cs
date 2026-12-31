using AgentTeam.Contracts;
using AgentTeam.Core.Abstractions;
using AgentTeam.Core.Domain;
using Microsoft.Extensions.Time.Testing;

namespace AgentTeam.Core.Tests.RepositoryContracts;

/// <summary>What every store does with pull requests: the in-memory one and SQLite pass the same tests.</summary>
public abstract class PullRequestStoreContractTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);

    protected abstract ITeamStore CreateStore();

    /// <summary>A store with the projects alpha and beta, each with two tasks.</summary>
    private async Task<(ITeamStore Store, Seeded Alpha, Seeded Beta)> SeedAsync()
    {
        var store = CreateStore();
        var core = new TeamCore(store, new FakeTimeProvider(T0));
        return (store, await SeedProjectAsync(core, "alpha"), await SeedProjectAsync(core, "beta"));
    }

    private static async Task<Seeded> SeedProjectAsync(TeamCore core, string name)
    {
        var init = await core.Projects.InitAsync(new InitProjectRequest { Name = name, RootPath = "/tmp/" + name });
        var human = await core.Agents.ResolveAsync(init.Project.Id, init.HumanToken);
        var first = await core.Tasks.CreateAsync(human, new CreateTaskRequest { Title = "First" });
        var second = await core.Tasks.CreateAsync(human, new CreateTaskRequest { Title = "Second" });
        return new Seeded(init.Project.Id, first.Id, second.Id);
    }

    private sealed record Seeded(string ProjectId, string Task1, string Task2)
    {
        public PullRequest PullRequest(int number) => new(ProjectId, $"pr-{number}", $"https://github.com/o/r/pull/{number}", "o/r", number);
        public TaskPullRequest Link(string task, int number) => new(ProjectId, task, $"pr-{number}", "human", T0.AddMinutes(number));
    }

    [Fact]
    public async Task A_pull_request_is_found_by_its_address_in_its_project_only()
    {
        var (store, alpha, beta) = await SeedAsync();
        var saved = alpha.PullRequest(1);
        var elsewhere = new PullRequest(alpha.ProjectId, "pr-2", "https://git.example.org/x/7", null, null);
        await store.WriteAsync(async s =>
        {
            await s.PullRequests.SaveAsync(saved);
            await s.PullRequests.SaveAsync(elsewhere);
            return 0;
        });

        Assert.Equal(saved, await store.ReadAsync(s => s.PullRequests.FindByUrlAsync(alpha.ProjectId, saved.Url)));
        Assert.Equal(elsewhere, await store.ReadAsync(s => s.PullRequests.FindByUrlAsync(alpha.ProjectId, elsewhere.Url)));
        Assert.Null(await store.ReadAsync(s => s.PullRequests.FindByUrlAsync(beta.ProjectId, saved.Url)));
        Assert.Null(await store.ReadAsync(s => s.PullRequests.FindByUrlAsync(alpha.ProjectId, saved.Url + "0")));
    }

    [Fact]
    public async Task Saving_again_replaces_what_was_read_about_it()
    {
        var (store, alpha, _) = await SeedAsync();
        var missing = alpha.PullRequest(1) with { Problem = PullRequestProblem.NotFound };
        var merged = alpha.PullRequest(1) with
        {
            State = PullRequestState.Merged,
            MergeCommit = new string('a', 40),
            MergedAt = T0.AddTicks(1),
            CheckedAt = T0.AddHours(1),
        };

        foreach (var expected in new[] { missing, merged })
        {
            await store.WriteAsync(async s =>
            {
                await s.PullRequests.SaveAsync(expected);
                return 0;
            });
            Assert.Equal(expected, await store.ReadAsync(s => s.PullRequests.FindByUrlAsync(alpha.ProjectId, expected.Url)));
        }
    }

    [Fact]
    public async Task A_link_is_made_once_and_keeps_its_author()
    {
        var (store, alpha, beta) = await SeedAsync();
        var link = alpha.Link(alpha.Task1, 1);

        var results = await store.WriteAsync(async s =>
        {
            await s.PullRequests.SaveAsync(alpha.PullRequest(1));
            return (await s.PullRequests.LinkAsync(link), await s.PullRequests.LinkAsync(link with { LinkedBy = "dev-1" }));
        });

        Assert.Equal((true, false), results);
        Assert.Equal([link], await store.ReadAsync(s => s.PullRequests.ListLinksAsync(alpha.ProjectId)));
        Assert.Empty(await store.ReadAsync(s => s.PullRequests.ListLinksAsync(beta.ProjectId)));
    }

    [Fact]
    public async Task Only_linked_pull_requests_are_listed()
    {
        var (store, alpha, beta) = await SeedAsync();
        await store.WriteAsync(async s =>
        {
            foreach (var number in new[] { 3, 2, 1 })
            {
                await s.PullRequests.SaveAsync(alpha.PullRequest(number));
            }
            await s.PullRequests.LinkAsync(alpha.Link(alpha.Task2, 3));
            await s.PullRequests.LinkAsync(alpha.Link(alpha.Task1, 1));
            await s.PullRequests.LinkAsync(alpha.Link(alpha.Task2, 1));
            return 0;
        });

        Assert.Equal(["pr-1", "pr-3"], (await store.ReadAsync(s => s.PullRequests.ListLinkedAsync(alpha.ProjectId))).Select(p => p.Id));
        Assert.Equal([(alpha.Task2, "pr-3"), (alpha.Task1, "pr-1"), (alpha.Task2, "pr-1")],
            (await store.ReadAsync(s => s.PullRequests.ListLinksAsync(alpha.ProjectId))).Select(l => (l.TaskId, l.PullRequestId)));
        Assert.Empty(await store.ReadAsync(s => s.PullRequests.ListLinkedAsync(beta.ProjectId)));
    }

    [Fact]
    public async Task Removing_the_last_link_keeps_the_pull_request()
    {
        var (store, alpha, _) = await SeedAsync();
        var results = await store.WriteAsync(async s =>
        {
            await s.PullRequests.SaveAsync(alpha.PullRequest(1));
            await s.PullRequests.LinkAsync(alpha.Link(alpha.Task1, 1));
            return (await s.PullRequests.UnlinkAsync(alpha.ProjectId, alpha.Task2, "pr-1"),
                await s.PullRequests.UnlinkAsync(alpha.ProjectId, alpha.Task1, "pr-1"),
                await s.PullRequests.UnlinkAsync(alpha.ProjectId, alpha.Task1, "pr-1"));
        });

        Assert.Equal((false, true, false), results);
        Assert.Empty(await store.ReadAsync(s => s.PullRequests.ListLinkedAsync(alpha.ProjectId)));
        Assert.NotNull(await store.ReadAsync(s => s.PullRequests.FindByUrlAsync(alpha.ProjectId, alpha.PullRequest(1).Url)));
    }

    [Fact]
    public async Task The_check_status_is_kept_for_each_project()
    {
        var (store, alpha, beta) = await SeedAsync();
        var failed = new PullRequestCheckStatus(alpha.ProjectId)
        {
            LastAttemptAt = T0,
            LastBy = "dev-1",
            LastProblem = PullRequestCheckProblem.SignedOut,
        };
        var succeeded = failed with { Periodic = true, LastSuccessAt = T0.AddMinutes(5), LastProblem = null };

        foreach (var expected in new[] { failed, succeeded })
        {
            await store.WriteAsync(async s =>
            {
                await s.PullRequests.SaveCheckAsync(expected);
                return 0;
            });
            Assert.Equal(expected, await store.ReadAsync(s => s.PullRequests.GetCheckAsync(alpha.ProjectId)));
        }
        Assert.Equal(new PullRequestCheckStatus(beta.ProjectId), await store.ReadAsync(s => s.PullRequests.GetCheckAsync(beta.ProjectId)));
    }

    [Fact]
    public async Task A_write_that_fails_leaves_no_pull_request_and_no_link()
    {
        var (store, alpha, _) = await SeedAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteAsync<int>(async s =>
        {
            await s.PullRequests.SaveAsync(alpha.PullRequest(1));
            await s.PullRequests.LinkAsync(alpha.Link(alpha.Task1, 1));
            await s.PullRequests.SaveCheckAsync(new PullRequestCheckStatus(alpha.ProjectId) { Periodic = true });
            throw new InvalidOperationException("stop");
        }));

        Assert.Null(await store.ReadAsync(s => s.PullRequests.FindByUrlAsync(alpha.ProjectId, alpha.PullRequest(1).Url)));
        Assert.Empty(await store.ReadAsync(s => s.PullRequests.ListLinksAsync(alpha.ProjectId)));
        Assert.False((await store.ReadAsync(s => s.PullRequests.GetCheckAsync(alpha.ProjectId))).Periodic);
    }
}
