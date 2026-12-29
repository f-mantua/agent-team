using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentTeam.Cli.Config;

/// <summary>
/// `TEAM.md` (T-48): `team init` writes it once from the template and nothing updates it, so each copy carries the version
/// of the template it came from, in a comment line. Only that line is compared: a project may change all the rest.
/// </summary>
public static partial class TeamFile
{
    public const string Name = "TEAM.md";

    /// <summary>The version of the installed template: raised with every change of its text (a test checks it).</summary>
    public static int TemplateVersion { get; } = VersionIn(Template().Split('\n'))
        ?? throw new InvalidOperationException("The TEAM.md template has no version line.");

    /// <summary>The installed template, with its placeholders.</summary>
    public static string Template()
    {
        var assembly = typeof(TeamFile).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("Templates.TEAM.md", StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The warning when the TEAM.md in an agent's folder is older than the installed template or has no version; null when it
    /// is not, or when the folder has none. Reads the file only: nothing about git, no change, never an error.
    /// </summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="workdir">The agent's folder.</param>
    /// <param name="templateVersion">The version to compare with (tests); default: <see cref="TemplateVersion"/>.</param>
    public static string? Warning(string agent, string workdir, int? templateVersion = null)
    {
        var installed = templateVersion ?? TemplateVersion;
        var path = Path.Combine(workdir, Name);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            var version = VersionIn(File.ReadLines(path));
            if (version >= installed)
            {
                return null;
            }
            var problem = version is { } old
                ? $"has version {Text(old)}, the installed template has version {Text(installed)}"
                : $"has no version, so it is older than the installed template (version {Text(installed)})";
            return $"warning: {agent}: {path} {problem}: the agent may follow outdated rules. Update the file by hand.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"warning: {agent}: cannot read {path}: {ex.Message}";
        }
    }

    private static string Text(int version) => version.ToString(CultureInfo.InvariantCulture);

    private static int? VersionIn(IEnumerable<string> lines) =>
        lines.Select(l => VersionLine().Match(l)).FirstOrDefault(m => m.Success) is { } found
            ? int.Parse(found.Groups[1].ValueSpan, CultureInfo.InvariantCulture)
            : null;

    [GeneratedRegex(@"^<!-- agent-team: TEAM\.md template version ([0-9]{1,9})\b")]
    private static partial Regex VersionLine();
}
