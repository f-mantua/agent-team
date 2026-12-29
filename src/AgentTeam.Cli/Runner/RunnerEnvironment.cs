using System.Text.Json;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// The environment of the agent's CLI, the same for turns and attach (contracts/runner.md): the adapter's variables
/// plus TEAM_AGENT, AGENT_TEAM_RUNNER=1, AGENT_TEAM_RUNNER_DIR, AGENT_TEAM_PROJECT and AGENT_TEAM_SERVER (these win), and
/// for an imported Docker server the variable that makes the CLI trust its certificate (T-51).
/// </summary>
public static class RunnerEnvironment
{
    public const string Runner = "AGENT_TEAM_RUNNER";
    public const string RunnerDir = "AGENT_TEAM_RUNNER_DIR";

    /// <summary>A PEM file of certificates to trust besides the usual ones: Node (Claude Code, Copilot CLI).</summary>
    public const string NodeCertificates = "NODE_EXTRA_CA_CERTS";

    /// <summary>The same for Codex, which ignores the Node variable.</summary>
    public const string CodexCertificates = "CODEX_CA_CERTIFICATE";

    /// <param name="invocation">The CLI's command from its adapter.</param>
    /// <param name="files">The runner's folder.</param>
    /// <param name="agent">The agent, its project and server.</param>
    /// <param name="variable">Reads a variable the CLI would inherit (tests); default: this process's environment.</param>
    public static CliInvocation Apply(CliInvocation invocation, RunnerFiles files, RunnerAgent agent, Func<string, string?>? variable = null)
    {
        var environment = new Dictionary<string, string>(invocation.Environment, StringComparer.Ordinal)
        {
            [CliEnvironment.AgentVariable] = agent.Agent.Name,
            [Runner] = "1",
            [RunnerDir] = files.Directory,
            [CliEnvironment.ProjectVariable] = agent.ProjectId,
            [CliEnvironment.ServerVariable] = agent.ServerUrl,
        };
        TrustServer(environment, files, agent, invocation.WorkingDirectory, variable ?? Environment.GetEnvironmentVariable);
        return invocation with { Environment = environment };
    }

    /// <summary>
    /// The Docker server's certificate is self-signed: without this the agent's CLI refuses its MCP endpoint. Checks stay on;
    /// one more certificate is trusted. A file the human already set in the variable is kept, in a bundle with ours.
    /// </summary>
    private static void TrustServer(Dictionary<string, string> environment, RunnerFiles files, RunnerAgent agent, string workdir, Func<string, string?> variable)
    {
        try
        {
            if (!Uri.TryCreate(agent.ServerUrl, UriKind.Absolute, out var server)
                || ComposeOwner.CertificateFile(files.DataDirectory, server) is not { } certificate)
            {
                return;
            }
            var codex = agent.Agent.Cli == "codex";
            var name = codex ? CodexCertificates : NodeCertificates;
            // Codex reads SSL_CERT_FILE only when its own variable is not set.
            var theirs = NullIfEmpty(variable(name)) ?? (codex ? NullIfEmpty(variable("SSL_CERT_FILE")) : null);
            environment[name] = theirs is null ? certificate : Bundle(files, Path.GetFullPath(theirs, workdir), certificate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The agent still has the `team` CLI: a problem with these files must not stop its turn.
        }
    }

    private static string Bundle(RunnerFiles files, string theirs, string certificate)
    {
        string first;
        try
        {
            first = File.ReadAllText(theirs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return certificate; // the CLI could not have read it either
        }
        files.EnsureDirectory();
        AdminCommand.WritePrivate(files.CertificatesPath, first.TrimEnd() + "\n" + File.ReadAllText(certificate).TrimEnd() + "\n");
        return files.CertificatesPath;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
