using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Tests;

/// <summary>Several agents join at the same moment from their own CLI processes: no token may be lost.</summary>
public sealed class CredentialStoreTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("agent-team-cred-").FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public async Task Concurrent_saves_from_separate_stores_keep_every_token()
    {
        const int agents = 40;

        await Task.WhenAll(Enumerable.Range(0, agents).Select(i => Task.Run(() =>
            new CredentialStore(dir).Save("p1", $"dev-{i}", $"token-{i}"))));

        var store = new CredentialStore(dir);
        Assert.All(Enumerable.Range(0, agents), i => Assert.Equal($"token-{i}", store.Get("p1", $"dev-{i}")));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void The_file_is_readable_by_the_owner_only()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions");
            return;
        }
        var store = new CredentialStore(dir);

        store.Save("p1", "dev-1", "secret");

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(store.FilePath));
    }

    [Fact]
    public void A_broken_file_stays_an_error_and_is_not_set_aside()
    {
        // 006 T010: AtomicJsonFile sets broken files aside by default; credentials.json keeps its 0.4 behaviour.
        var store = new CredentialStore(dir);
        File.WriteAllText(store.FilePath, "{ not json");

        var ex = Assert.Throws<CliException>(() => store.Get("p1", "human"));

        Assert.Contains("Invalid credentials file", ex.Message, StringComparison.Ordinal);
        Assert.Throws<CliException>(() => store.Save("p1", "human", "t"));
        Assert.Equal("{ not json", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void ProjectsWith_lists_the_projects_holding_a_token_for_that_agent()
    {
        var store = new CredentialStore(dir);
        store.Save("p1", "human", "h1");
        store.Save("p1", "dev-1", "d1");
        store.Save("p2", "dev-1", "d2");
        store.Save("p3", "human", "h3");

        Assert.Equal(["p1", "p3"], store.ProjectsWith("human").Order(StringComparer.Ordinal));
        Assert.Empty(new CredentialStore(Path.Combine(dir, "none")).ProjectsWith("human"));
    }
}
