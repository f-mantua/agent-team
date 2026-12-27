using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli;
using AgentTeam.Cli.Config;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// QA probe for T-39 round 2: the real CLI process, its stdin pipe and the real shell script that rewrites the volume file.
/// Only `docker` is a stand-in: it runs the command locally with /data mapped to a temporary folder.
/// </summary>
public sealed class QaComposeScript39Tests
{
    private const string Right = "https://127.0.0.1:55199";
    private const string Wrong = "https://127.0.0.1:5199";

    private const string Docker = """
        #!/bin/sh
        shift 4
        n=$#
        rewrite=0
        while [ "$n" -gt 0 ]; do
          a=$1; shift
          case "$a" in /data/*) a="$QA_DATA/${a#/data/}";; *mktemp*) rewrite=1;; esac
          set -- "$@" "$a"
          n=$((n-1))
        done
        if [ "$rewrite" = 1 ] && [ -n "$QA_CUT" ]; then head -c 20 | "$@"; else exec "$@"; fi
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the connection to the container breaks: the script gets only a part of the file
    public async Task The_volume_file_is_rewritten_whole_and_private_or_not_at_all(bool cut)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "needs sh");
        var root = Directory.CreateTempSubdirectory("qa39-").FullName;
        try
        {
            var data = Directory.CreateDirectory(Path.Combine(root, "data")).FullName;
            var home = Directory.CreateDirectory(Path.Combine(root, "home")).FullName;
            var bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            var shim = Path.Combine(bin, "docker");
            File.WriteAllText(shim, Docker.ReplaceLineEndings("\n") + "\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using (var rsa = RSA.Create(2048))
            {
                var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                var san = new SubjectAlternativeNameBuilder();
                san.AddIpAddress(IPAddress.Loopback);
                request.CertificateExtensions.Add(san.Build());
                using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
                File.WriteAllText(Path.Combine(data, "server.crt"), certificate.ExportCertificatePem());
            }
            File.WriteAllText(Path.Combine(data, "admin.token"), "admin");
            var volume = new CredentialStore(data);
            volume.Save("one", "human", "token-one", Right);
            volume.Save("two", "human", "token-two-è", Wrong);
            volume.Save("two", "agent", "token-agent", Right);
            var before = File.ReadAllText(volume.FilePath);

            var cli = typeof(CliApp).Assembly.Location;
            var self = Path.ChangeExtension(typeof(QaComposeScript39Tests).Assembly.Location, null);
            var info = new ProcessStartInfo(Environment.ProcessPath is { } p && Path.GetFileName(p) == "dotnet" ? p : "dotnet")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in new[] { "exec", "--runtimeconfig", self + ".runtimeconfig.json", "--depsfile", self + ".deps.json", cli, "admin", "import-compose", "--server", Right })
                info.ArgumentList.Add(arg);
            foreach (var name in new[] { "TEAM_AGENT", "AGENT_TEAM_RUNNER", "AGENT_TEAM_SERVER" }) info.Environment.Remove(name);
            info.Environment["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH");
            info.Environment["HOME"] = home;
            info.Environment[CliEnvironment.HomeVariable] = Path.Combine(home, ".agent-team");
            info.Environment["QA_DATA"] = data;
            info.Environment["QA_CUT"] = cut ? "1" : "";
            using var process = Process.Start(info)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await process.WaitForExitAsync(limit.Token);
            var text = await stdout + await stderr;

            Assert.Equal("token-one", new CredentialStore(Path.Combine(home, ".agent-team")).Get("one", "human", Right));
            Assert.DoesNotContain("token-", text, StringComparison.Ordinal);
            // No temporary copy of the credentials is left (.lock is the store's own empty lock file).
            Assert.Equal(["credentials.json", "credentials.json.lock"],
                Directory.EnumerateFiles(data, "credentials.json*").Select(Path.GetFileName).Order(StringComparer.Ordinal));
            if (cut)
            {
                Assert.NotEqual(0, process.ExitCode);
                Assert.Contains("could not update", text, StringComparison.Ordinal);
                Assert.Equal(before, File.ReadAllText(volume.FilePath));
                return;
            }
            Assert.True(process.ExitCode == 0, text);
            Assert.Null(volume.Get("one", "human", Right));
            Assert.Equal("token-two-è", volume.Get("two", "human", Wrong));
            Assert.Equal("token-agent", volume.Get("two", "agent", Right));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(volume.FilePath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
