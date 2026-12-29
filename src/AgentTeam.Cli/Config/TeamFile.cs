using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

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
    /// The warning when the TEAM.md in an agent's folder is missing, is older than the installed template, has no version or
    /// cannot be read; otherwise null. Reads the file only: nothing about git, no change, never an error.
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
            if (!Path.Exists(path))
            {
                return $"warning: {agent}: no {path}: the agent works without the team's rules. Copy the project's file there (`team init` writes it).";
            }
            using var handle = Open(path);
            if (handle.Type != FileHandleType.RegularFile)
            {
                return $"warning: {agent}: cannot read {path}: not a regular file";
            }
            using var reader = new StreamReader(new FileStream(handle, FileAccess.Read));
            var version = VersionIn(Lines(reader));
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

    /// <summary>
    /// Opens the file to read, whatever it is, without waiting: on Unix a plain open of a named pipe blocks until somebody
    /// writes to it. The caller checks the type on the handle, so the file cannot be swapped after the check.
    /// </summary>
    private static SafeFileHandle Open(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        // O_RDONLY | O_NONBLOCK | O_NOCTTY | O_CLOEXEC
        var flags = OperatingSystem.IsMacOS() ? 0x4 | 0x20000 | 0x1000000 : 0x800 | 0x100 | 0x80000;
        var handle = new SafeFileHandle(UnixOpen(path, flags), ownsHandle: true);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException(Marshal.GetPInvokeErrorMessage(error));
        }
        return handle;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int UnixOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    private static IEnumerable<string> Lines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            yield return line;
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
