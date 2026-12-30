using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Services;

namespace AgentTeam.Cli.Tests;

/// <summary>Second review of T-78: other ways a credential reaches a log, and what is masked without being one.</summary>
public sealed class Review78SecondProbe : IDisposable
{
    readonly string _home = Directory.CreateTempSubdirectory("review78b-").FullName;
    readonly string _token = "A2b" + new TokenService().NewToken()[3..];

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Theory]
    [InlineData("\u001b[01;31m\u001b[K{0}\u001b[m\u001b[K")] // grep --color
    [InlineData("\u001b[2K{0}")]
    [InlineData("\u001b[1G{0}")]
    [InlineData("\u001b(B{0}")]
    [InlineData("\u001b[38:5:2m{0}")]
    [InlineData("\u001b]0;title\u0007{0}")]
    [InlineData("a\\\\n{0}")]
    [InlineData("a\\\\\\n{0}\\\\\\n")]
    [InlineData("a\\b{0}")]
    [InlineData("a\\f{0}")]
    [InlineData("a%253D{0}")]
    [InlineData("a\\x3d{0}")]
    [InlineData("a\\075{0}")]
    [InlineData("token={0}&x=1")]
    [InlineData("token={0}\\u0026x=1")]
    [InlineData("token={0}%26x")]
    [InlineData("\u00e9{0}\u00e9")]
    [InlineData("{0}.")]
    [InlineData("{0}=")]
    public void Clean_masks_it(string line) =>
        Assert.DoesNotContain(_token, SecretRedaction.Clean(string.Format(null, line, _token)), StringComparison.Ordinal);

    [Fact]
    public void A_log_masks_it_as_the_name_of_a_property()
    {
        var files = RunnerFiles.For(_home, "01P", "dev");
        files.AppendLog(new JsonObject { ["event"] = "x", ["input"] = new JsonObject { [_token] = 1 } });
        Assert.DoesNotContain(_token, string.Concat(files.LogFiles().Select(File.ReadAllText)), StringComparison.Ordinal);
    }

    /// <summary>These are valid JSON: the reason is a missing field or a wrong value, not "Invalid JSON".</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"to\":[\"dev\"],\"type\":\"nonsense\",\"body\":\"x\"}")]
    [InlineData("{\"to\":5,\"type\":\"info\",\"body\":\"x\"}")]
    public async Task A_wrong_field_is_not_reported_as_invalid_json(string request)
    {
        var problem = Assert.ThrowsAny<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<SendMessageRequest>(request, TeamJson.Options));
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        await new AgentTeam.Server.Rest.ErrorMapping(_ => throw new Microsoft.AspNetCore.Http.BadHttpRequestException("x", 400, problem),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentTeam.Server.Rest.ErrorMapping>.Instance).InvokeAsync(context);
        context.Response.Body.Position = 0;
        var answer = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"Missing or wrong value in the JSON body at line {problem.LineNumber + 1}, byte {problem.BytePositionInLine + 1}.", answer);
    }

    [Fact]
    public void Redacted_property_names_keep_distinct_values_and_leave_the_source_intact()
    {
        var source = new JsonObject { ["[redacted]"] = 0, [_token] = 1, ["A1b" + _token[3..]] = 2 };
        var clean = SecretRedaction.CleanObject(source);
        Assert.True(source.ContainsKey(_token));
        Assert.DoesNotContain(_token[3..], clean.ToJsonString());
        Assert.Equal([0, 1, 2], clean.Select(pair => pair.Value!.GetValue<int>()).Order());
    }
}
