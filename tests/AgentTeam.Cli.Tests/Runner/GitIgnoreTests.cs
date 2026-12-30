using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>The reader of `.gitignore` says what git says.</summary>
public sealed class GitIgnoreTests : ClassifierFixture
{
    public GitIgnoreTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "names that Windows does not allow");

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
            var repo = Directory.CreateDirectory(Path.Combine(Root, "r" + round)).FullName;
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

    /// <summary>The reader of `.gitignore` says what git says.</summary>
    [Theory]
    [InlineData("*.log\n!keep.log")]
    [InlineData("!keep.log\n*.log")]
    [InlineData("/out\n")]
    [InlineData("out/\n!out/a.log")]
    [InlineData("src/*.log")]
    [InlineData("src/**/a.log")]
    [InlineData("**/deep")]
    [InlineData("src/**")]
    [InlineData("src/*\n!src/keep.log")]
    [InlineData("deep/a.log")]
    [InlineData("a.lo[a-g]\nkee[!x].log")]
    [InlineData("a.lo?")]
    [InlineData("# *.log\n\\#x\n\\!y\nkeep.log  ")]
    [InlineData("a\\.log")]
    [InlineData("**")]
    [InlineData("*\n!*/\n!*.log")]
    [InlineData("[a")]
    [InlineData("out/\r\n*.log\r\n")]
    [InlineData("/\n*.txt")]
    public void Git_ignore_is_read_as_git_reads_it(string rules)
    {
        string[] files = ["a.log", "keep.log", "b.txt", "#x", "!y", "out/a.log", "out/in/b", "src/a.log", "src/keep.log", "src/deep/a.log", "src/deep/b", "deep/a.log", "[a"];
        foreach (var file in files)
        {
            Text(file);
        }
        Text(".gitignore", rules);
        Text("src/deep/.gitignore", "!a.log\n");
        Git("init", "-q");
        var ignored = Git("-c", "core.excludesFile=/dev/null", "ls-files", "-z", "-o", "-i", "--exclude-standard").Split('\0');

        var ours = new GitIgnore(Work);
        Assert.Equal(files.Where(f => ignored.Contains(f)), files.Where(f => ours.Ignored(Path.Combine(Work, f), isFolder: false)));
    }
}
