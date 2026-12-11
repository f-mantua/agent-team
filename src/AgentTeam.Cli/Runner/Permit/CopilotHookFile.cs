using System.Text.Json.Nodes;

namespace AgentTeam.Cli.Runner.Permit;

/// <summary>
/// The user-level Copilot hook file that `team up` installs (contracts/adapters.md, FR-025): a `permissionRequest`
/// hook running `team permit --copilot-hook`, for every Copilot session of the user (permit does nothing outside a runner).
/// </summary>
public static class CopilotHookFile
{
    public const string FileName = "agent-team.json";

    /// <summary>`$COPILOT_HOME/hooks/agent-team.json`, or `~/.copilot/hooks/agent-team.json`.</summary>
    public static string PathFor(CliEnvironment env)
    {
        var home = env.Variable("COPILOT_HOME") is { Length: > 0 } custom ? custom : Path.Combine(env.UserHome, ".copilot");
        return Path.Combine(home, "hooks", FileName);
    }

    /// <summary>
    /// The file's JSON. <paramref name="maxPermissionTimeoutMinutes"/> is the longest permission timeout of the
    /// project's agents: the hook gets one more minute, so permit always answers before Copilot gives up on it.
    /// </summary>
    public static string Content(string teamExecutable, int maxPermissionTimeoutMinutes)
    {
        var hook = new JsonObject
        {
            ["type"] = "command",
            ["bash"] = $"{BashQuote(teamExecutable)} permit --copilot-hook",
            ["powershell"] = $"& {PowerShellQuote(teamExecutable)} permit --copilot-hook",
            ["timeoutSec"] = (maxPermissionTimeoutMinutes + 1) * 60,
        };
        var file = new JsonObject
        {
            ["version"] = 1,
            ["hooks"] = new JsonObject { ["permissionRequest"] = new JsonArray(hook) },
        };
        return file.ToJsonString(new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n";
    }

    /// <summary>Single quotes for POSIX shells: a quote inside becomes '\''.</summary>
    static string BashQuote(string path) => "'" + path.Replace("'", @"'\''", StringComparison.Ordinal) + "'";

    /// <summary>Single quotes for PowerShell: a quote inside is doubled.</summary>
    static string PowerShellQuote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
}
