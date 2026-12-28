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

    /// <summary>Largest permissionTimeoutMinutes agents.json accepts (contracts/agents-file.md).</summary>
    public const int MaxPermissionTimeoutMinutes = 120;

    /// <summary>010: largest leadTimeoutMinutes (60) and undoSeconds (600) agents.json accepts, in minutes.</summary>
    public const int MaxDelegationMinutes = 60 + 10;

    /// <summary>
    /// The file's JSON. The file is global (one per user, every project): its timeout is the largest permission timeout
    /// allowed plus one minute, so permit, which answers at each agent's own timeout, always answers before Copilot gives up.
    /// </summary>
    public static string Content(string teamExecutable)
    {
        var hook = new JsonObject
        {
            ["type"] = "command",
            ["bash"] = $"{BashQuote(teamExecutable)} permit --copilot-hook",
            ["powershell"] = $"& {PowerShellQuote(teamExecutable)} permit --copilot-hook",
            ["timeoutSec"] = (MaxDelegationMinutes + MaxPermissionTimeoutMinutes + 1) * 60,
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
    internal static string BashQuote(string path) => "'" + path.Replace("'", @"'\''", StringComparison.Ordinal) + "'";

    /// <summary>Single quotes for PowerShell: a quote inside is doubled.</summary>
    static string PowerShellQuote(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";
}
