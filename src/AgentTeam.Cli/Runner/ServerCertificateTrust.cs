using System.Text.Json;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;

namespace AgentTeam.Cli.Runner;

/// <summary>
/// T-51: makes an agent's CLI trust the self-signed certificate of an imported Docker server; without it the CLI refuses
/// the server's MCP endpoint. Certificate checks stay on: one more certificate is trusted.
/// </summary>
internal static class ServerCertificateTrust
{
    /// <summary>A PEM file of certificates to trust besides the usual ones: Node (Claude Code, Copilot CLI).</summary>
    private const string NodeCertificates = "NODE_EXTRA_CA_CERTS";

    /// <summary>The same for Codex, which ignores the Node variable.</summary>
    private const string CodexCertificates = "CODEX_CA_CERTIFICATE";

    /// <summary>Codex reads it only when <see cref="CodexCertificates"/> is not set.</summary>
    private const string OpenSslCertificates = "SSL_CERT_FILE";

    /// <summary>What `team admin import-compose` says about the certificate it saved in <paramref name="certificateFile"/>.</summary>
    public static string ImportedText(string certificateFile) => string.Join(Environment.NewLine,
        "Imported local owner access. Trust the public certificate exported from /data/server.crt in your browser before opening the board.",
        "Agents started by `team up` trust it by themselves. For the MCP tools in a session you open yourself, set before starting it:",
        $"  Claude Code, Copilot CLI: {NodeCertificates}={certificateFile}",
        $"  Codex CLI: {CodexCertificates}={certificateFile}");

    /// <summary>
    /// Adds the variable of the agent's CLI to <paramref name="environment"/>, only when its server is an imported Docker one.
    /// A file the human already set in that variable stays trusted, in a bundle with the server's certificate.
    /// </summary>
    /// <param name="environment">The variables given to the CLI.</param>
    /// <param name="files">The runner's folder.</param>
    /// <param name="agent">The agent and its server.</param>
    /// <param name="workdir">The CLI's working directory: a relative path in an inherited variable starts there.</param>
    /// <param name="inherited">Reads a variable the CLI would inherit.</param>
    public static void Apply(IDictionary<string, string> environment, RunnerFiles files, RunnerAgent agent, string workdir, Func<string, string?> inherited)
    {
        try
        {
            if (!Uri.TryCreate(agent.ServerUrl, UriKind.Absolute, out var server)
                || ComposeOwner.CertificateFile(DataDirectory(files), server) is not { } certificate)
            {
                return;
            }
            var codex = agent.Agent.Cli == "codex";
            var name = codex ? CodexCertificates : NodeCertificates;
            var theirs = NullIfEmpty(inherited(name)) ?? (codex ? NullIfEmpty(inherited(OpenSslCertificates)) : null);
            environment[name] = theirs is null ? certificate : Bundle(files, Path.GetFullPath(theirs, workdir), certificate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The agent still has the `team` CLI: a problem with these files must not stop its turn.
        }
    }

    /// <summary>The data folder that holds runners/&lt;projectId&gt;/&lt;agent&gt;, where the import saved the certificate.</summary>
    private static string DataDirectory(RunnerFiles files) => Path.GetFullPath(Path.Combine(files.Directory, "..", "..", ".."));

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
        var bundle = Path.Combine(files.Directory, "certificates.pem");
        AdminCommand.WritePrivate(bundle, first.TrimEnd() + "\n" + File.ReadAllText(certificate).TrimEnd() + "\n");
        return bundle;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
