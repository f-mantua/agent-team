using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Tests;

public sealed class OwnerOnlyFilesTests : SecretFixture
{
    [Fact]
    public void Browser_redirect_is_private_escaped_and_removed_on_close()
    {
        var url = $"https://localhost/board/p#token={token}&x=<demo>";
        string path;
        using (var file = BrowserOpener.CreateRedirect(url))
        {
            path = file.Name;
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var html = reader.ReadToEnd();
            Assert.Contains($"0;url=https://localhost/board/p#token={token}&amp;x=&lt;demo&gt;", html);
            Assert.Contains("no-referrer", html);
            Assert.DoesNotContain("<demo>", html);
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Credential_directory_files_and_locks_are_private()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = dirs.DataDir;
        new CredentialStore(dir).Save("01P", "dev", token, "https://localhost");
        using var server = AgentTeam.Storage.Sqlite.InstanceLock.Serve(dir);
        var rw = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(rw | UnixFileMode.UserExecute, File.GetUnixFileMode(dir));
        foreach (var path in Directory.GetFiles(dir)) Assert.Equal(rw, File.GetUnixFileMode(path));
    }

    [Fact]
    public void Every_file_of_a_runner_is_for_its_owner_only()
    {
        if (OperatingSystem.IsWindows()) return;
        var files = Files with { LogLimitBytes = 200 };
        using var runner = files.TryLockRunner();
        using var session = files.TryLockSession();
        for (var i = 0; i < 5; i++) files.LogCli(1, new string('x', 100), false);
        files.WriteState(State());
        files.WriteAgent(Agent);
        const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(files.Directory) & Others);
        var open = new List<string>();
        foreach (var file in Directory.EnumerateFiles(dirs.DataDir, "*", SearchOption.AllDirectories))
        {
            var mode = File.GetUnixFileMode(file);
            if ((mode & Others) != 0) open.Add($"{Path.GetFileName(file)} {mode}");
        }
        Assert.Empty(open);
    }
}
