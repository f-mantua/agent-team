using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AgentTeam.Cli;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>
/// T-36 #21: a project human whose credential expired or was revoked gets a new one offline, with the server stopped, from
/// its data folder (`team admin reset-human`); contracts/network.md "offline owner reset".
/// </summary>
public sealed class ResetHumanTests
{
    private static string[] Reset(E2EHarness h, params string[] more) =>
        ["admin", "reset-human", "--data-dir", h.DataDir, "--server", h.ServerUrl, .. more];

    private static async Task<HttpStatusCode> MeAsync(E2EHarness h, string project, string token)
    {
        using var http = h.Http(token);
        return (await http.GetAsync(Routes.Fill(Routes.Me, ("projectId", project)))).StatusCode;
    }

    [Fact]
    public async Task A_human_who_revoked_their_own_session_recovers_with_the_server_stopped()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("reset");
        var id = await h.InitProjectAsync(dir, "reset", ("alice", "dev"));
        var lost = h.Token(id, "human");
        var alice = h.Token(id, "alice");
        var human = Assert.Single((await h.TeamAsync(dir, "sessions", "--json")).Json<SessionDto[]>(), s => s.Scope == "human");
        Assert.Equal(0, (await h.TeamAsync(dir, "revoke", human.Id)).ExitCode);
        Assert.NotEqual(0, (await h.TeamAsync(dir, "members")).ExitCode);

        var running = await h.TeamAsync(dir, Reset(h));
        Assert.NotEqual(0, running.ExitCode);
        Assert.Contains("Stop the server", running.Error, StringComparison.Ordinal);
        Assert.Equal(lost, h.Token(id, "human"));

        await h.StopServerAsync();
        var reset = await h.TeamAsync(dir, Reset(h));
        Assert.True(reset.ExitCode == 0, reset.Error);
        var fresh = h.Token(id, "human");
        Assert.NotEqual(lost, fresh);
        Assert.Contains("team sessions", reset.Out, StringComparison.Ordinal);
        Assert.DoesNotContain(fresh, reset.Out + reset.Error, StringComparison.Ordinal);

        await h.StartServerAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(h, id, lost));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(h, id, alice));
        Assert.Equal(0, (await h.TeamAsync(dir, "invite", "bob", "--role", "dev")).ExitCode);
        Assert.Equal(0, (await h.TeamAsync(dir, "renew")).ExitCode);
    }

    [Fact]
    public async Task A_reset_invalidates_a_working_credential_and_its_board_links()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("leaked");
        var id = await h.InitProjectAsync(dir, "leaked");
        var leaked = h.Token(id, "human");
        var invite = await h.TeamAsync(dir, "invite", "bob", "--role", "dev");
        Assert.Equal(0, invite.ExitCode);
        BoardAccessDto link;
        using (var http = h.Http(leaked))
        {
            var created = await http.PostAsync(Routes.Fill(Routes.BoardAccess, ("projectId", id)), null);
            link = await E2EHarness.ReadAsync<BoardAccessDto>(created);
        }
        await h.StopServerAsync();

        // From any folder, by project name.
        var reset = await h.TeamAsync(h.NewProjectDir("elsewhere"), Reset(h, "--project", "leaked"));

        Assert.True(reset.ExitCode == 0, reset.Error);
        await h.StartServerAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(h, id, leaked));
        var env = h.Env(dir) with { In = new StringReader(invite.Out) };
        Assert.NotEqual(0, await CliApp.RunAsync(["join", "bob", "--role", "dev", "--invite-stdin"], env));
        using var board = h.Http(link.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await board.GetAsync(Routes.Fill(Routes.BoardView, ("projectId", id)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(h, id, h.Token(id, "human")));
    }

    [Fact]
    public async Task Agents_missing_servers_and_wrong_folders_are_refused()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("guard");
        var id = await h.InitProjectAsync(dir, "guard", ("alice", "dev"));
        await h.StopServerAsync();
        var before = h.Token(id, "human");

        foreach (var variable in new[] { "TEAM_AGENT", "AGENT_TEAM_RUNNER" })
        {
            var env = h.Env(dir);
            var error = new StringWriter();
            env = env with { Error = error, Out = new StringWriter(), Variables = new Dictionary<string, string?>(env.Variables) { [variable] = "alice" } };
            Assert.NotEqual(0, await CliApp.RunAsync(Reset(h), env));
            Assert.Contains("refused inside an agent session", error.ToString(), StringComparison.Ordinal);
        }
        Assert.Contains("Only the human", (await h.TeamAsync(dir, ["--as", "alice", .. Reset(h)])).Error, StringComparison.Ordinal);
        Assert.Contains("--server", (await h.TeamAsync(dir, "admin", "reset-human", "--data-dir", h.DataDir)).Error, StringComparison.Ordinal);
        Assert.Contains("nope", (await h.TeamAsync(dir, Reset(h, "--project", "nope"))).Error, StringComparison.Ordinal);
        var empty = h.NewProjectDir("empty");
        var wrong = await h.TeamAsync(dir, "admin", "reset-human", "--data-dir", empty, "--server", h.ServerUrl);
        Assert.Contains("No Agent Team database", wrong.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));

        await h.StartServerAsync();
        Assert.Equal(before, h.Token(id, "human"));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(h, id, before));
    }

    [Fact]
    public async Task Compose_import_brings_the_reset_credential_from_the_volume_once()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("compose");
        var id = await h.InitProjectAsync(dir, "compose");
        await h.StopServerAsync();
        var origin = $"https://127.0.0.1:{h.Port}";
        // In the container AGENT_TEAM_HOME is the data folder: the new credential stays private in the volume.
        var container = h.Env(h.NewProjectDir("container"));
        container = container with
        {
            Out = new StringWriter(),
            Error = new StringWriter(),
            Variables = new Dictionary<string, string?> { [CliEnvironment.HomeVariable] = h.DataDir },
        };
        Assert.True(await CliApp.RunAsync(["admin", "reset-human", "--project", id, "--server", origin], container) == 0, container.Error.ToString());
        var issued = new CredentialStore(h.DataDir).Get(id, "human", origin);
        Assert.NotNull(issued);

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllText(Path.Combine(h.DataDir, "server.crt"), certificate.ExportCertificatePem());

        var output = new StringWriter();
        var host = h.Env(dir) with
        {
            Out = output,
            Error = output,
            ComposeExec = (_, command, _, _) =>
            {
                var path = Path.Combine(h.DataDir, Path.GetFileName(command[^1]));
                if (!File.Exists(path)) return Task.FromResult<string?>(null);
                if (command[0] != "rm") return Task.FromResult<string?>(File.ReadAllText(path));
                File.Delete(path);
                return Task.FromResult<string?>("");
            },
        };
        var wrong = $"https://127.0.0.1:{(h.Port == 5200 ? 5201 : 5200)}";
        Assert.Equal(0, await CliApp.RunAsync(["admin", "import-compose", "--server", wrong], host));
        Assert.Contains("warning:", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("--server", output.ToString(), StringComparison.Ordinal);
        Assert.Null(new CredentialStore(host.DataDirectory).Get(id, "human", wrong));
        Assert.Equal(issued, new CredentialStore(h.DataDir).Get(id, "human", origin));

        string[] import = ["admin", "import-compose", "--server", origin];
        Assert.True(await CliApp.RunAsync(import, host) == 0, output.ToString());

        var store = new CredentialStore(host.DataDirectory);
        Assert.Equal(issued, store.Get(id, "human", origin));
        Assert.DoesNotContain(issued, output.ToString(), StringComparison.Ordinal);
        // Gone from the volume: a later import must not bring back a credential renewed since.
        Assert.False(File.Exists(Path.Combine(h.DataDir, "credentials.json")));
        store.Save(id, "human", "renewed", origin);
        Assert.Equal(0, await CliApp.RunAsync(import, host));
        Assert.Equal("renewed", store.Get(id, "human", origin));
    }
}
