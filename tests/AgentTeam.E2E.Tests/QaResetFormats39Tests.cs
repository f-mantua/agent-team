using System.Net;
using System.Text.Json;
using AgentTeam.Cli.Config;
using AgentTeam.Contracts;

namespace AgentTeam.E2E.Tests;

/// <summary>QA probe for T-39 round 3: a reset with a wrong --server, then the right one, over every saved credential format.</summary>
public sealed class QaResetFormats39Tests
{
    private const string Wrong = "https://127.0.0.1:5199";

    [Fact]
    public async Task The_second_reset_leaves_one_working_human_entry_and_every_other_entry_as_it_was()
    {
        await using var h = await E2EHarness.StartAsync();
        var dir = h.NewProjectDir("formats");
        var id = await h.InitProjectAsync(dir, "formats", ("alice", "dev"));
        var alice = h.Token(id, "alice");
        var store = new CredentialStore(Path.Combine(h.Home, ".agent-team"));
        await h.StopServerAsync();
        Dictionary<string, Dictionary<string, string>> Read() =>
            JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(store.FilePath))!;
        var all = Read();
        all[id]["human"] = "first-v2-human"; // the first v2 format: token and origin apart
        all[id]["@origin:human"] = Wrong;
        all[id]["bob"] = "legacy-bob"; // before v2: no origin
        all[id]["carol"] = "first-v2-carol";
        all[id]["@origin:carol"] = Wrong;
        all[id]["@bound:humanoid|" + Wrong] = "similar-name";
        all["other"] = new() { ["human"] = "other-legacy", ["@bound:human|" + Wrong] = "other-bound" };
        File.WriteAllText(store.FilePath, JsonSerializer.Serialize(all));
        var kept = all[id].Where(e => e.Key is not ("human" or "@origin:human") && !e.Key.StartsWith("@bound:human|", StringComparison.Ordinal)).ToDictionary();

        var first = await h.TeamAsync(dir, "admin", "reset-human", "--data-dir", h.DataDir, "--server", Wrong);
        Assert.True(first.ExitCode == 0, first.Error);
        var dead = store.Get(id, "human", Wrong)!;
        var second = await h.TeamAsync(dir, "admin", "reset-human", "--data-dir", h.DataDir, "--server", h.ServerUrl);
        Assert.True(second.ExitCode == 0, second.Error);

        var after = Read();
        var human = Assert.Single(after[id], e => e.Key == "human" || e.Key == "@origin:human" || e.Key.StartsWith("@bound:human|", StringComparison.Ordinal));
        Assert.Equal("@bound:human|" + h.ServerUrl, human.Key);
        Assert.DoesNotContain(dead, File.ReadAllText(store.FilePath), StringComparison.Ordinal);
        Assert.Equal(kept.OrderBy(e => e.Key, StringComparer.Ordinal), after[id].Where(e => e.Key != human.Key).OrderBy(e => e.Key, StringComparer.Ordinal));
        Assert.Equal(all["other"], after["other"]);

        await h.StartServerAsync();
        foreach (var (token, expected) in new[] { (human.Value, HttpStatusCode.OK), (alice, HttpStatusCode.OK), (dead, HttpStatusCode.Unauthorized) })
        {
            using var http = h.Http(token);
            Assert.Equal(expected, (await http.GetAsync(Routes.Fill(Routes.Me, ("projectId", id)))).StatusCode);
        }
    }
}
