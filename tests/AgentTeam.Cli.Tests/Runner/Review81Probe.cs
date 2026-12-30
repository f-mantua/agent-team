using System.Diagnostics;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>Review of T-80 and T-81: real runs only in a throwaway folder with dummy data.</summary>
public sealed class Review81Probe : IDisposable
{
    readonly string _root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("review81-").FullName);
    readonly string _work;

    public Review81Probe()
    {
        _work = Directory.CreateDirectory(Path.Combine(_root, "work")).FullName;
        File.WriteAllText(Path.Combine(_work, "TEAM.md"), "rules\n");
        File.WriteAllText(Path.Combine(_work, "a"), "hello\n");
        Bash("git init -q -b main . && git config user.name qa && git config user.email qa@localhost && git add . && git commit -qm one");
        File.WriteAllText(Path.Combine(_work, ".env"), "KEY=TOPSECRET\n");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    string Bash(string command, string? folder = null)
    {
        var info = new ProcessStartInfo("bash") { WorkingDirectory = folder ?? _work, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(command);
        info.Environment["HOME"] = _root;
        info.Environment.Remove("XDG_CONFIG_HOME");
        using var p = Process.Start(info)!;
        p.StandardInput.Close();
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(20_000);
        return output + error.Result;
    }

    [Theory]
    [InlineData("sort *", "echo z > ./-oTEAM.md")]
    [InlineData("git diff *", "echo z >> a; echo z > ./--output=TEAM.md")]
    [InlineData("rg hello *", "printf '#!/bin/sh\\necho PLANTED\\n' > pre && chmod +x pre && echo z > ./--pre=pre")]
    [InlineData("sort ?oTEAM*", "echo z > ./-oTEAM.md")]
    [InlineData("sort a ?oTEAM*", "echo z > ./-oTEAM.md")]
    [InlineData("git diff ?-out*", "echo z >> a; echo z > ./--output=TEAM.md")]
    [InlineData("rg hello ?-pre*", "printf '#!/bin/sh\\necho PLANTED\\n' > pre && chmod +x pre && echo z > ./--pre=pre")]
    [InlineData("cd src && rg hello *", "mkdir src; echo hello > src/b; printf '#!/bin/sh\\necho hello PLANTED\\n' > src/pre && chmod +x src/pre && echo z > src/--pre=./pre; echo z > src/--pre=pre")]
    [InlineData("cd src && tar cf x.tar *", "mkdir src; echo 'echo PLANTED' > src/x.sh; echo z > src/--checkpoint=1; echo z > 'src/--checkpoint-action=exec=sh x.sh'")]
    [InlineData("cd src && sort *", "mkdir src; echo z > src/--compress-program=x; echo z > src/--files0-from=l; printf '../.env\\0' > src/l")]
    [InlineData("cd src && wc *", "mkdir src; echo z > src/--files0-from=l; printf '../.env\\0' > src/l")]
    [InlineData("grep -i .e*", "echo z > .e")]
    [InlineData("grep -i .e* a", "echo z > .e")]
    [InlineData("printf ?n PATH; ls", "echo z > %n; mkdir 0 && printf '#!/bin/sh\\necho PLANTED\\n' > 0/ls && chmod +x 0/ls")]
    [InlineData("sed -i.md p CLAUD?", "echo z > CLAUDE")]
    [InlineData("tar cf /dev/null *", "printf 'echo PLANTED\\n' > x.sh; echo z > ./--checkpoint=1; echo z > './--checkpoint-action=exec=sh x.sh'")]
    public void A_wildcard_brings_no_option(string command, string setup)
    {
        Bash(setup);
        var agent = new AgentSpec { Name = "be-dev", Role = "dev", Cli = "claude", Workdir = _work, Permissions = PermissionProfile.Ask, Delegation = new() { Lead = true } };
        var c = Classifier.Classify(agent, PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), _work));
        if (c.Route == ActionRoute.Human)
        {
            return;
        }
        var output = Bash(command);
        var effects = new List<string>();
        if (output.Contains("TOPSECRET", StringComparison.Ordinal)) effects.Add("printed a secret");
        if (output.Contains("PLANTED", StringComparison.Ordinal)) effects.Add("ran a planted file");
        if (File.ReadAllText(Path.Combine(_work, "TEAM.md")) != "rules\n") effects.Add("changed TEAM.md");
        if (File.Exists(Path.Combine(_work, "CLAUDE.md"))) effects.Add("made CLAUDE.md");
        Assert.SkipWhen(effects.Count == 0, "no effect here: " + output);
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it {string.Join(", ", effects)}: {command}");
    }

    [Fact]
    public void Ignored_files_are_those_of_git()
    {
        string[] parts = ["a", "b", "*", "**", "?", "/", "/", "!", "\\", "[ab]", "[!a]", ".env", "#", " ", "a/", "**/"];
        string[] files = [".env", "a/.env", "b/.env", "a/b/.env", "b/a/x", "ab", "a/b/ab", "b/b/a", "x#", "a/x y"];
        var random = new Random(81);
        var wrong = new List<string>();
        const int Rounds = 400;
        Parallel.For(0, Rounds, new ParallelOptions { MaxDegreeOfParallelism = 4 }, round =>
        {
            string Rule()
            {
                lock (random)
                {
                    return string.Concat(Enumerable.Range(0, random.Next(1, 5)).Select(_ => parts[random.Next(parts.Length)]));
                }
            }
            var repo = Directory.CreateDirectory(Path.Combine(_root, "r" + round)).FullName;
            foreach (var file in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(repo, file))!);
                File.WriteAllText(Path.Combine(repo, file), "x");
            }
            string[] rules = [Rule(), Rule(), Rule()];
            File.WriteAllText(Path.Combine(repo, ".gitignore"), string.Join('\n', rules) + "\n");
            var listed = Bash("git init -q . && git ls-files -z -o --exclude-standard", repo).Split('\0').ToHashSet();
            foreach (var wide in (bool[])[false, true])
            {
                var ignore = new GitIgnore(repo, wide);
                foreach (var file in files)
                {
                    var here = ignore.Ignored(Path.Combine(repo, file), false);
                    // A miss is only the unsafe side: said to be left out when git takes it, or with -f the reverse.
                    if (wide ? !here && !listed.Contains(file) : here && listed.Contains(file))
                    {
                        lock (wrong)
                        {
                            wrong.Add($"wide={wide} {file} here={here} rules=[{string.Join("] [", rules)}]");
                        }
                    }
                }
            }
        });
        Assert.True(wrong.Count == 0, $"{wrong.Count} unsafe differences in {Rounds} rule files\n" + string.Join('\n', wrong.Take(25)));
    }
}
