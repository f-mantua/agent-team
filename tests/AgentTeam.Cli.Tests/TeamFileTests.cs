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
    public void A_folder_without_the_file_gets_no_warning() => Assert.Null(TeamFile.Warning("be-dev", dirs.Project, 3));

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
