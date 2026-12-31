using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Tests;

/// <summary>T-48: the version of the TEAM.md template, and the warning about a copy that is older.</summary>
public sealed class TeamFileTests : IDisposable
{
    /// <summary>
    /// SHA-256 of the template at each version. The template changed? Raise the version in its marker line and ADD a line
    /// here. Do not change an old line: the copies written with that version would never be reported.
    /// </summary>
    static readonly Dictionary<int, string> Released = new()
    {
        [1] = "b2a23051598f30d6ba30e93e2b6081924a3f273ece2072657b2720d9d7f9336b",
        [2] = "d5fdca80db7d809f447a7498d580e89403d9ac5493e624f59d9921e0d0de81dd",
        [3] = "b9ca373691b8e7a3a5a301b49c8ff8e5d7f787827b73cf27f7ca47c16ccf161f",
    };

    readonly TempDirs dirs = new();

    public void Dispose() => dirs.Dispose();

    string TeamMd => Path.Combine(dirs.Project, "TEAM.md");

    static string Marker(int version) => $"<!-- agent-team: TEAM.md template version {version} -->";

    [Fact]
    public void A_changed_template_has_a_new_version()
    {
        var template = TeamFile.Template().ReplaceLineEndings("\n");
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(template)));

        Assert.True(Released.GetValueOrDefault(TeamFile.TemplateVersion) == hash,
            $"Templates/TEAM.md is not the text recorded for version {TeamFile.TemplateVersion}. If that version is already in {nameof(Released)}, "
            + $"raise it in the marker line and run this test again; then add [{TeamFile.TemplateVersion}] = \"{hash}\".");
        Assert.Equal(Released.Keys.Max(), TeamFile.TemplateVersion);
    }

    [Theory]
    [InlineData("# TEAM.md\n\nRules.\n")]
    [InlineData("")]
    [InlineData("<!-- agent-team: TEAM.md template version x -->\n")]
    public void A_copy_without_a_version_is_reported_with_the_agent_and_the_file(string text)
    {
        File.WriteAllText(TeamMd, text);

        var warning = TeamFile.Warning("be-dev", dirs.Project, 3);

        Assert.StartsWith($"warning: be-dev: {TeamMd} has no version", warning, StringComparison.Ordinal);
        Assert.Equal(text, File.ReadAllText(TeamMd));
    }

    [Fact]
    public void An_older_copy_is_reported_with_both_versions()
    {
        File.WriteAllText(TeamMd, $"# TEAM.md\n{Marker(2)}\nRules.\n");

        var warning = TeamFile.Warning("be-dev", dirs.Project, 3);

        Assert.StartsWith($"warning: be-dev: {TeamMd} has version 2, the installed template has version 3", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)] // written by a newer team
    public void A_copy_that_is_not_older_is_fine_also_with_the_projects_own_text(int version)
    {
        File.WriteAllText(TeamMd, $"Our own title\r\n{Marker(version)}\r\nChanged rules.\r\n\r\n## Our rules\r\nMore.\r\n");

        Assert.Null(TeamFile.Warning("be-dev", dirs.Project, 3));
    }

    [Fact]
    public void A_folder_without_the_file_is_reported() =>
        Assert.StartsWith($"warning: be-dev: no {TeamMd}: ", TeamFile.Warning("be-dev", dirs.Project, 3), StringComparison.Ordinal);

    [Fact]
    public async Task A_named_pipe_is_a_warning_and_does_not_block()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix named pipes");
            return;
        }
        Assert.Equal(0, mkfifo(TeamMd, 0x180)); // 600

        // Nobody writes to the pipe: a plain open would wait for ever.
        var warning = await Task.Run(() => TeamFile.Warning("be-dev", dirs.Project, 3), TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal($"warning: be-dev: cannot read {TeamMd}: not a regular file", warning);
    }

    [Fact]
    public void A_link_to_a_device_is_a_warning()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix devices");
            return;
        }
        File.CreateSymbolicLink(TeamMd, "/dev/null");

        Assert.Equal($"warning: be-dev: cannot read {TeamMd}: not a regular file", TeamFile.Warning("be-dev", dirs.Project, 3));
    }

    [Fact]
    public void A_link_to_a_regular_file_is_read()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("links need a privilege on Windows");
            return;
        }
        var shared = Path.Combine(dirs.Root, "shared.md");
        File.WriteAllText(shared, Marker(3));
        File.CreateSymbolicLink(TeamMd, shared);

        Assert.Null(TeamFile.Warning("be-dev", dirs.Project, 3));
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [Fact]
    public void A_file_that_cannot_be_read_is_a_warning_not_an_error()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("needs Unix permissions and a user that is not root");
            return;
        }
        File.WriteAllText(TeamMd, Marker(3));
        File.SetUnixFileMode(TeamMd, UnixFileMode.None);

        Assert.StartsWith($"warning: be-dev: cannot read {TeamMd}", TeamFile.Warning("be-dev", dirs.Project, 3), StringComparison.Ordinal);
    }
}
