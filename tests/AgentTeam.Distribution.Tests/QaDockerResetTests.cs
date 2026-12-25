using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Distribution.Tests;

/// <summary>
/// QA probe (T-36 round 2): the SECURITY.md Docker recovery with real containers sharing a volume. `docker run --rm` stands
/// in for `docker compose run --rm server`; own container, volume and free port, never the Compose project.
/// </summary>
public sealed class QaDockerResetTests(DockerTests.Image image) : IClassFixture<DockerTests.Image>
{
    [Fact]
    public async Task Reset_human_refuses_beside_the_running_container_then_recovers_through_the_volume()
    {
        await using var c = await image.RunAsync();
        Assert.True(await c.WaitHealthyAsync(TimeSpan.FromSeconds(15)), await c.LogsAsync());
        using var http = await c.ClientAsync();
        var created = await http.PostAsJsonAsync($"{c.Url}/api/v2/projects", new { name = "recover" }, TeamJson.Options);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var project = await created.Content.ReadFromJsonAsync<JsonElement>(TeamJson.Options);
        var id = project.GetProperty("project").GetProperty("id").GetString()!;
        var lost = project.GetProperty("humanToken").GetString()!;
        Task<Repo.Result> ResetAsync() => DockerTests.Docker("run", "--rm", "-v", c.Name + ":/data", DockerTests.Image.Tag,
            "admin", "reset-human", "--project", id, "--server", c.Url);
        async Task<HttpStatusCode> MeAsync(string token)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await http.GetAsync($"{c.Url}/api/v2/projects/{id}/agents/me");
            return res.StatusCode;
        }

        var beside = await ResetAsync();
        Assert.NotEqual(0, beside.ExitCode);
        Assert.Contains("Stop the server", beside.Error, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, await MeAsync(lost));

        Assert.Equal(0, (await DockerTests.Docker("stop", "--time", "10", c.Name)).ExitCode);
        var reset = await ResetAsync();
        Assert.True(reset.ExitCode == 0, reset.Error);
        Assert.Equal(0, (await DockerTests.Docker("start", c.Name)).ExitCode);
        Assert.True(await c.WaitHealthyAsync(TimeSpan.FromSeconds(15)), await c.LogsAsync());

        // The same commands `team admin import-compose` runs in the container.
        var left = await DockerTests.Docker("exec", c.Name, "sh", "-c", "cat \"$1\" 2>/dev/null", "sh", "/data/credentials.json");
        Assert.True(left.ExitCode == 0, left.Error);
        var mode = await DockerTests.Docker("exec", c.Name, "stat", "-c", "%a", "/data/credentials.json");
        Assert.Equal("600", mode.Out.Trim());
        var fresh = JsonDocument.Parse(left.Out).RootElement.GetProperty(id).EnumerateObject()
            .Select(p => p.Value.GetString()!).First(v => v.Length > 20 && !v.StartsWith("http", StringComparison.Ordinal));
        Assert.DoesNotContain(fresh, reset.Out + reset.Error, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, await MeAsync(lost));
        Assert.Equal(HttpStatusCode.OK, await MeAsync(fresh));
        Assert.Equal(0, (await DockerTests.Docker("exec", c.Name, "rm", "/data/credentials.json")).ExitCode);
    }
}
