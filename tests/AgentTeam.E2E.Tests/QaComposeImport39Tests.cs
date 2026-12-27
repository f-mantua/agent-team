using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli;
using AgentTeam.Cli.Config;

namespace AgentTeam.E2E.Tests;

/// <summary>QA probe for T-39 d: import-compose when the volume holds credentials for more than one origin.</summary>
public sealed class QaComposeImport39Tests
{
    private const string Right = "https://127.0.0.1:55199";
    private const string Wrong = "https://127.0.0.1:5199";

    private static CliEnvironment Host(E2EHarness h, string dir, StringWriter output)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllText(Path.Combine(h.DataDir, "server.crt"), certificate.ExportCertificatePem());
        return h.Env(dir) with
        {
            Out = output,
            Error = output,
            ComposeExec = (_, command, input, _) =>
            {
                var path = Path.Combine(h.DataDir, Path.GetFileName(command[^1]));
                if (!File.Exists(path)) return Task.FromResult<string?>(null);
                if (input != null)
                {
                    Assert.DoesNotContain(input, command);
                    File.WriteAllText(path, input);
                    return Task.FromResult<string?>("");
                }
                if (command[0] != "rm") return Task.FromResult<string?>(File.ReadAllText(path));
                File.Delete(path);
                return Task.FromResult<string?>("");
            },
        };
    }

    private static async Task ResetAsync(E2EHarness h, string id, string origin)
    {
        var env = h.Env(h.NewProjectDir("container")) with
        {
            Out = new StringWriter(),
            Error = new StringWriter(),
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = h.DataDir },
        };
        Assert.True(await CliApp.RunAsync(["admin", "reset-human", "--project", id, "--server", origin], env) == 0, env.Error.ToString());
    }

    [Fact] // Two projects reset, the second with a mistyped origin.
    public async Task Import_does_not_destroy_the_credential_it_warns_about()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("one");
        var one = await h.InitProjectAsync(dir, "one");
        var two = await h.InitProjectAsync(h.NewProjectDir("two"), "two");
        await h.StopServerAsync();
        await ResetAsync(h, one, Right);
        await ResetAsync(h, two, Wrong);
        var issued = new CredentialStore(h.DataDir).Get(two, "human", Wrong);
        Assert.NotNull(issued);
        var output = new StringWriter();
        var host = Host(h, dir, output);

        Assert.Equal(0, await CliApp.RunAsync(["admin", "import-compose", "--server", Right], host));

        Assert.Contains("warning:", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("stay in the volume", output.ToString(), StringComparison.Ordinal);
        var local = new CredentialStore(host.DataDirectory);
        Assert.NotNull(local.Get(one, "human", Right));
        Assert.Null(new CredentialStore(h.DataDir).Get(one, "human", Right));
        Assert.Equal(issued, new CredentialStore(h.DataDir).Get(two, "human", Wrong));

        local.Save(one, "human", "renewed", Right);
        Assert.Equal(0, await CliApp.RunAsync(["admin", "import-compose", "--server", Right], host));
        Assert.Equal("renewed", local.Get(one, "human", Right));
        Assert.Equal(0, await CliApp.RunAsync(["admin", "import-compose", "--server", Wrong], host));
        Assert.Equal(issued, local.Get(two, "human", Wrong));
        Assert.False(File.Exists(Path.Combine(h.DataDir, "credentials.json")));
    }
}
