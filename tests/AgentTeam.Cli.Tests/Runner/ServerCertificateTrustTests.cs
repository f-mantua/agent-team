using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli.Runner;
using AgentTeam.TestSupport;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>The agents' CLIs trust the self-signed certificate of an imported Docker server, and only that one more (contracts/runner.md).</summary>
public sealed class ServerCertificateTrustTests : IDisposable
{
    const string DockerServer = "https://127.0.0.1:5199";

    readonly TempDirs dirs = new();
    readonly RunnerFiles files;

    public ServerCertificateTrustTests() => files = RunnerFiles.For(dirs.DataDir, "01PROJECT", "be-dev");

    public void Dispose() => dirs.Dispose();

    string CertificateFile => Path.Combine(dirs.DataDir, "compose-5199.crt");

    /// <summary>`team admin import-compose` against a fake volume with this certificate.</summary>
    async Task<string> ImportAsync(string pem)
    {
        var env = Cli.Offline(dirs) with
        {
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = dirs.DataDir },
            ComposeExec = (_, command, _, _) => Task.FromResult<string?>(command[^1] switch
            {
                "/data/server.crt" => pem,
                "/data/admin.token" => "owner-secret",
                _ => null,
            }),
        };
        var res = await Cli.RunAsync(env, ["admin", "import-compose", "--server", DockerServer]);
        Assert.True(res.ExitCode == 0, res.Error);
        return res.Out;
    }

    /// <summary>The environment a runner gives its agent's CLI, with the runner's own variables in <paramref name="inherited"/>.</summary>
    IReadOnlyDictionary<string, string> AgentEnvironment(string cli, string server = DockerServer, params (string Name, string Value)[] inherited)
    {
        var agent = new RunnerAgent("01PROJECT", server, new AgentSpec { Name = "be-dev", Role = "dev", Cli = cli, Workdir = "/work/shop" });
        var invocation = new CliInvocation("/usr/bin/" + cli, [], "/work/shop", new Dictionary<string, string>());
        return RunnerEnvironment.Apply(invocation, files, agent, name => inherited.FirstOrDefault(i => i.Name == name).Value).Environment;
    }

    [Fact]
    public async Task Import_compose_saves_the_public_certificate_alone_and_says_how_a_cli_trusts_it()
    {
        var pem = LoopbackCertificate.NewPem();

        var output = await ImportAsync(pem);

        Assert.Equal(pem.Trim(), File.ReadAllText(CertificateFile).Trim());
        Assert.Contains($"NODE_EXTRA_CA_CERTS={CertificateFile}", output, StringComparison.Ordinal);
        Assert.Contains($"CODEX_CA_CERTIFICATE={CertificateFile}", output, StringComparison.Ordinal);
        Assert.DoesNotContain("owner-secret", output, StringComparison.Ordinal);
    }

    [Theory] // Checked against the real CLIs; Codex ignores the Node variable.
    [InlineData("claude", "NODE_EXTRA_CA_CERTS", "CODEX_CA_CERTIFICATE")]
    [InlineData("copilot", "NODE_EXTRA_CA_CERTS", "CODEX_CA_CERTIFICATE")]
    [InlineData("codex", "CODEX_CA_CERTIFICATE", "NODE_EXTRA_CA_CERTS")]
    public async Task An_agents_cli_trusts_the_imported_certificate(string cli, string variable, string other)
    {
        await ImportAsync(LoopbackCertificate.NewPem());

        var environment = AgentEnvironment(cli);

        Assert.Equal(CertificateFile, environment[variable]);
        Assert.False(environment.ContainsKey(other));
    }

    [Fact]
    public async Task An_import_made_before_the_file_existed_works_and_an_old_file_is_replaced()
    {
        var pem = LoopbackCertificate.NewPem();
        await ImportAsync(pem);
        File.Delete(CertificateFile);

        Assert.Equal(CertificateFile, AgentEnvironment("claude")["NODE_EXTRA_CA_CERTS"]);
        Assert.Equal(pem.Trim(), File.ReadAllText(CertificateFile).Trim());

        File.WriteAllText(CertificateFile, LoopbackCertificate.NewPem());
        AgentEnvironment("claude");
        Assert.Equal(pem.Trim(), File.ReadAllText(CertificateFile).Trim());
    }

    [Theory]
    [InlineData("claude", "NODE_EXTRA_CA_CERTS", "NODE_EXTRA_CA_CERTS")]
    [InlineData("codex", "CODEX_CA_CERTIFICATE", "CODEX_CA_CERTIFICATE")]
    [InlineData("codex", "SSL_CERT_FILE", "CODEX_CA_CERTIFICATE")] // Codex reads it only without its own variable
    public async Task A_certificate_file_the_human_already_uses_stays_trusted(string cli, string theirs, string variable)
    {
        var pem = LoopbackCertificate.NewPem();
        await ImportAsync(pem);
        var company = Path.Combine(dirs.Root, "company.pem");
        var companyPem = LoopbackCertificate.NewPem();
        File.WriteAllText(company, companyPem); // no newline at its end

        var bundle = AgentEnvironment(cli, DockerServer, (theirs, company))[variable];

        Assert.Equal(files.Directory, Path.GetDirectoryName(bundle));
        var all = new X509Certificate2Collection();
        all.ImportFromPemFile(bundle);
        Assert.Equal([companyPem, pem.Trim()], all.Select(c => c.ExportCertificatePem()));
        Assert.Equal(companyPem, File.ReadAllText(company));
    }

    [Fact]
    public async Task An_unreadable_certificate_file_of_the_human_does_not_stop_the_agent()
    {
        await ImportAsync(LoopbackCertificate.NewPem());

        var environment = AgentEnvironment("claude", DockerServer, ("NODE_EXTRA_CA_CERTS", Path.Combine(dirs.Root, "gone.pem")));

        Assert.Equal(CertificateFile, environment["NODE_EXTRA_CA_CERTS"]);
    }

    [Theory] // Only the imported server's certificate, and never a variable for another server.
    [InlineData("http://127.0.0.1:5199")]
    [InlineData("https://127.0.0.1:6000")]
    [InlineData("https://team.example:5199")]
    public async Task Other_servers_change_nothing(string server)
    {
        await ImportAsync(LoopbackCertificate.NewPem());

        Assert.False(AgentEnvironment("claude", server).ContainsKey("NODE_EXTRA_CA_CERTS"));
        Assert.False(AgentEnvironment("codex", server).ContainsKey("CODEX_CA_CERTIFICATE"));
    }
}
