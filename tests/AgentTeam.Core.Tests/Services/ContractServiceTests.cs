using AgentTeam.Contracts;
using AgentTeam.Core.Domain;

namespace AgentTeam.Core.Tests.Services;

public class ContractServiceTests
{
    private static Task<Team1> ChainAsync() =>
        Team1.CreateAsync(("lib-dev", "dev", "default"), ("api-dev", "dev", "default"), ("fe-dev", "dev", "default"));

    private static Task<ContractVersionDto> PublishAsync(Team1 t, string who, string content, string? summary = null) =>
        t.Core.Contracts.PublishAsync(t[who], "auth-lib", new PublishContractRequest { Content = content, Summary = summary, Description = "Auth" });

    [Fact]
    public async Task Publishing_creates_increasing_immutable_versions()
    {
        var t = await ChainAsync();
        var v1 = await PublishAsync(t, "lib-dev", "login(user, pwd): Token");
        var v2 = await PublishAsync(t, "lib-dev", "login(user, pwd, otp): Token", "aggiunto otp");

        Assert.Equal(1, v1.Version);
        Assert.Equal(2, v2.Version);
        Assert.Equal("lib-dev", v2.PublishedBy);
        Assert.Equal("login(user, pwd, otp): Token", (await t.Core.Contracts.GetAsync(t["fe-dev"], "auth-lib")).Content);
        Assert.Equal("login(user, pwd): Token", (await t.Core.Contracts.GetAsync(t["fe-dev"], "auth-lib", 1)).Content);
        var listed = Assert.Single(await t.Core.Contracts.ListAsync(t["fe-dev"]));
        Assert.Equal(2, listed.LatestVersion);
        Assert.Equal("lib-dev", listed.Owner);
        Assert.Contains(await t.Core.Events.ListAsync(t.ProjectId, null, 1000), e => e.Kind == EventKinds.ContractPublished);
    }

    [Fact]
    public async Task Subscribers_except_the_publisher_are_notified_of_new_versions()
    {
        var t = await ChainAsync();
        await PublishAsync(t, "lib-dev", "v1");
        await t.Core.Contracts.SubscribeAsync(t["api-dev"], "auth-lib");
        await t.Core.Contracts.SubscribeAsync(t["fe-dev"], "auth-lib");
        await t.Core.Contracts.SubscribeAsync(t["lib-dev"], "auth-lib");
        await t.Core.Contracts.UnsubscribeAsync(t["fe-dev"], "auth-lib");

        await PublishAsync(t, "lib-dev", "v2", "breaking: otp");

        var note = Assert.Single(await t.Core.Messaging.InboxAsync(t["api-dev"]));
        Assert.Equal(MessageType.Contract, note.Type);
        Assert.Contains(note.Refs, r => r.Kind == RefKind.Contract && r.Value == "auth-lib@2");
        Assert.Contains("v1 → v2", note.Body);
        Assert.Contains("breaking: otp", note.Body);
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["fe-dev"]));
        Assert.Empty(await t.Core.Messaging.InboxAsync(t["lib-dev"]));
        Assert.Equal(["api-dev", "lib-dev"], Assert.Single(await t.Core.Contracts.ListAsync(t["human"])).Subscribers);
    }

    [Fact]
    public async Task Errors_for_missing_contracts_versions_and_large_content()
    {
        var t = await ChainAsync();
        Assert.Equal(ErrorCodes.ContractNotFound, (await Assert.ThrowsAsync<TeamException>(() => t.Core.Contracts.GetAsync(t["fe-dev"], "auth-lib"))).Code);
        Assert.Equal(ErrorCodes.ContractNotFound, (await Assert.ThrowsAsync<TeamException>(() => t.Core.Contracts.SubscribeAsync(t["fe-dev"], "auth-lib"))).Code);
        await PublishAsync(t, "lib-dev", "v1");
        Assert.Equal(ErrorCodes.ContractNotFound, (await Assert.ThrowsAsync<TeamException>(() => t.Core.Contracts.GetAsync(t["fe-dev"], "auth-lib", 5))).Code);
        Assert.Equal(ErrorCodes.MessageTooLarge, (await Assert.ThrowsAsync<TeamException>(() => PublishAsync(t, "lib-dev", new string('x', 256 * 1024 + 1)))).Code);
        Assert.Equal(ErrorCodes.ValidationError, (await Assert.ThrowsAsync<TeamException>(() =>
            t.Core.Contracts.PublishAsync(t["lib-dev"], "Auth Lib", new PublishContractRequest { Content = "x" }))).Code);
    }
}
