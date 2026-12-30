using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentTeam.Contracts;
using AgentTeam.Core.Services;

namespace AgentTeam.Cli.Tests;

public sealed class SecretRedactionTests
{
    readonly string token = SecretFixture.NewCredential();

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
    public void Credentials_are_masked_next_to_escapes_and_delimiters(string line) =>
        Assert.DoesNotContain(token, SecretRedaction.Clean(string.Format(null, line, token)), StringComparison.Ordinal);

    [Fact]
    public void Redacted_property_names_keep_distinct_values_and_leave_the_source_intact()
    {
        var source = new JsonObject { ["[redacted]"] = 0, [token] = 1, ["A1b" + token[3..]] = 2 };
        var clean = SecretRedaction.CleanObject(source);
        Assert.True(source.ContainsKey(token));
        Assert.DoesNotContain(token[3..], clean.ToJsonString());
        Assert.Equal([0, 1, 2], clean.Select(pair => pair.Value!.GetValue<int>()).Order());
    }

    /// <summary>How often a real token would pass a rule that also wants a digit, a small and a capital letter.</summary>
    [Fact]
    public void Tokens_nearly_always_have_a_digit_and_both_kinds_of_letter()
    {
        var service = new TokenService();
        var without = Enumerable.Range(0, 100_000).Select(_ => service.NewToken()).Count(t => !(t.Any(char.IsAsciiDigit) && t.Any(char.IsAsciiLetterLower) && t.Any(char.IsAsciiLetterUpper)));
        TestContext.Current.TestOutputHelper!.WriteLine($"{without} of 100000 tokens lack one");
        Assert.InRange(without, 0, 200);
    }


    [Fact]
    public void Generated_credentials_use_43_characters_for_32_bytes()
    {
        var generated = new TokenService().NewToken();
        Assert.Equal(43, generated.Length);
        Assert.Equal(32, Convert.FromBase64String(generated.Replace('-', '+').Replace('_', '/') + "=").Length);
    }

    [Fact]
    public void Generated_credentials_are_masked()
    {
        var service = new TokenService();
        var missed = Enumerable.Range(0, 20_000).Select(_ => service.NewToken()).Count(t => SecretRedaction.Clean(t) == t);
        Assert.True(missed == 0, $"{missed} of 20000 real tokens are not masked");
    }

    [Fact]
    public async Task Tracked_source_and_documentation_are_preserved()
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = AppContext.BaseDirectory, RedirectStandardOutput = true };
        info.ArgumentList.Add("ls-files");
        info.ArgumentList.Add("-z");
        foreach (var ext in new[] { "cs", "md", "ts", "tsx", "yml", "sh", "json", "props" })
            info.ArgumentList.Add($":/*.{ext}");
        using var git = Process.Start(info)!;
        var listing = await git.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await git.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, git.ExitCode);
        var files = listing.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var path = Path.Combine(info.WorkingDirectory, file);
            if (!File.Exists(path)) continue;
            var lineNumber = 0;
            foreach (var line in File.ReadLines(path).Append(file))
            {
                lineNumber++;
                Assert.True(SecretRedaction.Clean(line) == line, $"Unexpected redaction in {file} at line {lineNumber}");
            }
        }
    }
}
