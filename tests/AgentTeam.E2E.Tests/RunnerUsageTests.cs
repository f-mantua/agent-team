using AgentTeam.Cli.Client;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

public sealed class RunnerUsageTests
{
    [Fact]
    public async Task Quiet_receipt_survives_database_reopen_and_remains_readable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("quiet");
        var project = await h.InitProjectAsync(dir, "quiet", ("dev", "dev"));
        using var dev = TeamApiClient.Create(h.Env(dir), h.ServerUrl, h.Token(project, "dev"));
        await dev.InboxAsync(project, true, 50, ct, managed: true);
        var sent = await h.TeamAsync(dir, "--as", "human", "send", "dev", "FYI", "--type", "info", "--no-wake");
        Assert.True(sent.ExitCode == 0, sent.Error);
        await h.StopServerAsync();
        await h.StartServerAsync();
        Assert.Empty(await dev.InboxAsync(project, true, 50, ct, managed: true));
        Assert.Equal("FYI", Assert.Single(await dev.InboxAsync(project, true, 50, ct, ack:true)).Body);
        Assert.Empty(await dev.InboxAsync(project, true, 50, ct));
    }

    [Fact]
    public async Task Budget_survives_restart_and_notifies_once_until_both_caps_are_released()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("usage");
        var project = await h.InitProjectAsync(dir, "usage", ("dev", "dev"));
        TeamApiClient Client(string name) => TeamApiClient.Create(h.Env(dir), h.ServerUrl, h.Token(project, name));
        using var human = Client("human");
        using var dev = Client("dev");
        var policy = await human.SetPolicyAsync(project, "dev", new(0, new(TokensPerHour: 10, UsdPerDay: 1)), ct);
        Task<Admission> Start(string id) => dev.StartAttemptAsync(project, "dev", id,
            new("claude", "session", true, policy.Revision), ct);
        var id = Ulid.NewUlid().ToString();
        Assert.True((await Start(id)).Admitted);
        var finish = new AttemptFinish(DateTimeOffset.UtcNow, "completed", "session", new(10, 0, 0, 2, 12), CumulativeUsd: 2);
        await dev.FinishAttemptAsync(project, "dev", id, finish, ct);
        await h.StopServerAsync();
        await h.StartServerAsync();
        await dev.FinishAttemptAsync(project, "dev", id, finish, ct);
        Assert.Equal(2, (await Start(Ulid.NewUlid().ToString())).Holds.Count);
        Assert.Single(await human.InboxAsync(project, false, 10, ct));
        Assert.Equal(12, (await human.UsageAsync(project, ct)).Agents["dev"].Tokens.Total);
        policy = await human.SetPolicyAsync(project, "dev", policy with { Limits = new(100, UsdPerDay: 1) }, ct);
        Assert.Single((await Start(Ulid.NewUlid().ToString())).Holds);
        policy = await human.SetPolicyAsync(project, "dev", policy with { Limits = null }, ct);
        Assert.True((await Start(Ulid.NewUlid().ToString())).Admitted);
        Assert.Single(await human.InboxAsync(project, false, 10, ct));
    }
}
