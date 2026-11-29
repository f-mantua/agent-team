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
}
