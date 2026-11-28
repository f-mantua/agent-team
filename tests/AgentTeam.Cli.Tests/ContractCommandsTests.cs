using AgentTeam.Contracts;

namespace AgentTeam.Cli.Tests;

public class ContractCommandsTests
{
    [Fact]
    public async Task Publish_show_list_and_subscribe()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();
        await h.JoinAsync("dev-1");
        await h.JoinAsync("tester", "tester");
        var file = Path.Combine(h.Dirs.Project, "auth.md");
        File.WriteAllText(file, "# auth v1\nPOST /login");

        var v1 = (await h.RunAsync("--as", "dev-1", "contract", "publish", "auth-lib", "auth.md", "--json")).Json<ContractVersionDto>();
        var subscribe = await h.RunAsync("--as", "tester", "contract", "subscribe", "auth-lib");
        File.WriteAllText(file, "# auth v2\nPOST /login\nPOST /logout");
        var v2 = await h.RunAsync("--as", "dev-1", "contract", "publish", "auth-lib", file, "--summary", "aggiunto logout");
        var latest = await h.RunAsync("contract", "show", "auth-lib");
        var first = (await h.RunAsync("contract", "show", "auth-lib", "--version", "1", "--json")).Json<ContractVersionDto>();
        var list = (await h.RunAsync("contract", "list", "--json")).Json<List<ContractDto>>();
        var listHuman = await h.RunAsync("contract", "list");
        var testerInbox = (await h.RunAsync("--as", "tester", "inbox", "--json")).Json<List<MessageDto>>();

        Assert.Equal(1, v1.Version);
        Assert.Equal(0, subscribe.ExitCode);
        Assert.Equal(0, v2.ExitCode);
        Assert.Contains("v2", v2.Out);
        Assert.Contains("# auth v2", latest.Out);
        Assert.Contains("aggiunto logout", latest.Out);
        Assert.Equal("# auth v1\nPOST /login", first.Content);
        var contract = Assert.Single(list);
        Assert.Equal(2, contract.LatestVersion);
        Assert.Contains("tester", contract.Subscribers);
        Assert.Contains("auth-lib", listHuman.Out);
        Assert.Contains(testerInbox, m => m.Type == MessageType.Contract);
    }

    [Fact]
    public async Task Publish_and_show_errors()
    {
        await using var h = await CliHarness.StartAsync();
        await h.SetupProjectAsync();

        var noFile = await h.RunAsync("contract", "publish", "auth-lib", "nope.md");
        var missing = await h.RunAsync("contract", "show", "ghost");
        var noVersion = await h.RunAsync("contract", "show", "ghost", "--version", "3");

        Assert.Equal(2, noFile.ExitCode);
        Assert.Contains("nope.md", noFile.Error);
        Assert.Equal(4, missing.ExitCode);
        Assert.StartsWith("error[contract_not_found]", missing.Error);
        Assert.Equal(4, noVersion.ExitCode);
    }
}
