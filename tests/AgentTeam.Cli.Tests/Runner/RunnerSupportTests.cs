using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli.Runner;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Runner pieces added in T-4 (specs/005 contracts/runner.md): interrupt file, CLI environment, process host, --version.</summary>
public sealed class RunnerSupportTests : IDisposable
{
    readonly TempDirs dirs = new();
    readonly RunnerFiles files;

    public RunnerSupportTests()
    {
        files = RunnerFiles.For(dirs.DataDir, "01PROJECT", "be-dev");
        files.EnsureDirectory();
    }

    public void Dispose() => dirs.Dispose();

    [Fact]
    public void Interrupt_request_is_written_read_and_cleared()
    {
        Assert.Null(files.ReadInterrupt());
        var at = new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);

        files.RequestInterrupt(new InterruptRequest("attach", at));

        Assert.Equal(new InterruptRequest("attach", at), files.ReadInterrupt());
        var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(files.InterruptPath)).RootElement;
        Assert.Equal("attach", json.GetProperty("by").GetString());
        Assert.Equal(at, json.GetProperty("at").GetDateTimeOffset());
        files.ClearInterrupt();
        Assert.Null(files.ReadInterrupt());
        files.ClearInterrupt();
    }

    [Fact]
    public void Runner_environment_adds_the_runner_variables_over_the_adapter_ones()
    {
        var agent = new RunnerAgent("01PROJECT", "http://127.0.0.1:5199",
            new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = "/work/shop" });
        var invocation = new CliInvocation("/usr/bin/claude", ["-p", "hi"], "/work/shop",
            new Dictionary<string, string> { ["MCP_TOOL_TIMEOUT"] = "960000", ["TEAM_AGENT"] = "someone-else" });

        var applied = RunnerEnvironment.Apply(invocation, files, agent);

        Assert.Equal(invocation.FileName, applied.FileName);
        Assert.Equal(invocation.Arguments, applied.Arguments);
        Assert.Equal(invocation.WorkingDirectory, applied.WorkingDirectory);
        Dictionary<string, string> expected = new()
        {
            ["MCP_TOOL_TIMEOUT"] = "960000",
            ["TEAM_AGENT"] = "be-dev",
            ["AGENT_TEAM_RUNNER"] = "1",
            ["AGENT_TEAM_RUNNER_DIR"] = files.Directory,
            ["AGENT_TEAM_PROJECT"] = "01PROJECT",
            ["AGENT_TEAM_SERVER"] = "http://127.0.0.1:5199",
        };
        Assert.Equal(expected.OrderBy(e => e.Key, StringComparer.Ordinal), applied.Environment.OrderBy(e => e.Key, StringComparer.Ordinal));
    }

    const string DockerServer = "https://127.0.0.1:5199";

    string CertificateFile => Path.Combine(dirs.DataDir, "compose-5199.crt");

    static string NewCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(System.Net.IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return certificate.ExportCertificatePem();
    }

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
        var pem = NewCertificate();

        var output = await ImportAsync(pem);

        Assert.Equal(pem.Trim(), File.ReadAllText(CertificateFile).Trim());
        Assert.Contains($"NODE_EXTRA_CA_CERTS={CertificateFile}", output, StringComparison.Ordinal);
        Assert.Contains($"CODEX_CA_CERTIFICATE={CertificateFile}", output, StringComparison.Ordinal);
        Assert.DoesNotContain("owner-secret", output, StringComparison.Ordinal);
    }

    [Theory] // T-51: checked against the real CLIs; Codex ignores the Node variable.
    [InlineData("claude", "NODE_EXTRA_CA_CERTS", "CODEX_CA_CERTIFICATE")]
    [InlineData("copilot", "NODE_EXTRA_CA_CERTS", "CODEX_CA_CERTIFICATE")]
    [InlineData("codex", "CODEX_CA_CERTIFICATE", "NODE_EXTRA_CA_CERTS")]
    public async Task An_agents_cli_trusts_the_imported_certificate(string cli, string variable, string other)
    {
        await ImportAsync(NewCertificate());

        var environment = AgentEnvironment(cli);

        Assert.Equal(CertificateFile, environment[variable]);
        Assert.False(environment.ContainsKey(other));
    }

    [Fact]
    public async Task An_import_made_before_the_file_existed_works_and_an_old_file_is_replaced()
    {
        var pem = NewCertificate();
        await ImportAsync(pem);
        File.Delete(CertificateFile);

        Assert.Equal(CertificateFile, AgentEnvironment("claude")["NODE_EXTRA_CA_CERTS"]);
        Assert.Equal(pem.Trim(), File.ReadAllText(CertificateFile).Trim());

        File.WriteAllText(CertificateFile, NewCertificate());
        AgentEnvironment("claude");
        Assert.Equal(pem.Trim(), File.ReadAllText(CertificateFile).Trim());
    }

    [Theory]
    [InlineData("claude", "NODE_EXTRA_CA_CERTS", "NODE_EXTRA_CA_CERTS")]
    [InlineData("codex", "CODEX_CA_CERTIFICATE", "CODEX_CA_CERTIFICATE")]
    [InlineData("codex", "SSL_CERT_FILE", "CODEX_CA_CERTIFICATE")] // Codex reads it only without its own variable
    public async Task A_certificate_file_the_human_already_uses_stays_trusted(string cli, string theirs, string variable)
    {
        var pem = NewCertificate();
        await ImportAsync(pem);
        var company = Path.Combine(dirs.Root, "company.pem");
        var companyPem = NewCertificate();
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
        await ImportAsync(NewCertificate());

        var environment = AgentEnvironment("claude", DockerServer, ("NODE_EXTRA_CA_CERTS", Path.Combine(dirs.Root, "gone.pem")));

        Assert.Equal(CertificateFile, environment["NODE_EXTRA_CA_CERTS"]);
    }

    [Theory] // Only the imported server's certificate, and never a variable for another server.
    [InlineData("http://127.0.0.1:5199")]
    [InlineData("https://127.0.0.1:6000")]
    [InlineData("https://team.example:5199")]
    public async Task Other_servers_change_nothing(string server)
    {
        await ImportAsync(NewCertificate());

        Assert.False(AgentEnvironment("claude", server).ContainsKey("NODE_EXTRA_CA_CERTS"));
        Assert.False(AgentEnvironment("codex", server).ContainsKey("CODEX_CA_CERTIFICATE"));
    }

    [Fact]
    public void Cli_environment_starts_real_processes_by_default()
    {
        var env = Cli.Offline(dirs);

        Assert.IsType<ProcessHost>(env.Processes);
    }

    [Fact]
    public async Task Read_version_is_not_blocked_by_a_lot_of_stderr()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("sh script");
            return;
        }
        var script = Path.Combine(dirs.Root, "noisy");
        File.WriteAllText(script, "#!/bin/sh\nhead -c 300000 /dev/zero | tr '\\0' x >&2\necho '2.1.341 (Claude Code)'\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var output = await ExecutableLocator.ReadVersionAsync(script, new Dictionary<string, string>(), TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal("2.1.341 (Claude Code)", output);
    }

    [Fact]
    public async Task A_version_probe_cancelled_by_the_caller_is_killed_and_reaped()
    {
        // PR #14 second review (item 7): Ctrl+C on doctor/up/run-agent must not leave a hung `--version` behind.
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("sh script");
            return;
        }
        var pidFile = Path.Combine(dirs.Root, "probe.pid");
        var script = Path.Combine(dirs.Root, "hung");
        File.WriteAllText(script, $"#!/bin/sh\necho $$ > '{pidFile}'\nexec sleep 60\n");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var cts = new CancellationTokenSource();

        var probe = ExecutableLocator.ReadVersionAsync(script, new Dictionary<string, string>(), TimeSpan.FromSeconds(60), cts.Token);
        for (var i = 0; i < 500 && !(File.Exists(pidFile) && File.ReadAllText(pidFile).Trim().Length > 0); i++)
            await Task.Delay(10);
        var pid = int.Parse(File.ReadAllText(pidFile).Trim(), System.Globalization.CultureInfo.InvariantCulture);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(Directory.Exists($"/proc/{pid}"), "the probe should be killed and reaped");
    }

    [Theory]
    [InlineData(@"C:\npm\copilot.cmd", true)]
    [InlineData(@"C:\npm\copilot.BAT", true)]
    [InlineData(@"C:\npm\copilot.exe", false)]
    [InlineData("/usr/bin/claude", false)]
    public void Batch_launchers_are_not_supported(string path, bool batch)
    {
        // PR #14 second review (item 2): never run through cmd.exe.
        Assert.Equal(batch ? $"batch launcher {path} is not supported; install the native executable" : null,
            ExecutableLocator.BatchLauncherProblem(path));
    }
}
