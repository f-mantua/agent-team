using AgentTeam.Cli.Config;

// Not "...Tests.Config": that would hide AgentTeam.Cli.Config from the other tests' `Config.X` references.
namespace AgentTeam.Cli.Tests.DataFiles;

/// <summary>
/// 006 T005: the local JSON files of the data folder (credentials.json, projects.json, profiles.json) are written one
/// way: exclusive lock file, read-modify-write, owner-only unique temp file, atomic rename.
/// </summary>
public class AtomicJsonFileTests
{
    private sealed record Counter(int Value, List<string> Names);

    private static AtomicJsonFile<Counter> File(TempDirs dirs, string name = "counter.json") =>
        new(Path.Combine(dirs.DataDir, name), () => new Counter(0, []));

    [Fact]
    public void A_missing_file_reads_as_empty_and_an_update_creates_it()
    {
        using var dirs = new TempDirs();
        var file = File(dirs);

        Assert.Equal(0, file.Read().Value);
        var written = file.Update(c => c with { Value = 1 });

        Assert.Equal(1, written.Value);
        Assert.Equal(1, file.Read().Value);
        Assert.True(System.IO.File.Exists(file.Path));
    }

    [Fact]
    public void An_update_leaves_no_temporary_file_and_keeps_the_lock_file_apart()
    {
        using var dirs = new TempDirs();
        var file = File(dirs);

        file.Update(c => c with { Value = 2 });

        Assert.Equal(["counter.json", "counter.json.lock"],
            Directory.GetFiles(dirs.DataDir).Select(System.IO.Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_file_is_owner_only_and_so_is_its_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix permissions");
        using var dirs = new TempDirs();
        var file = File(dirs);

        file.Update(c => c with { Value = 1 });

        if (OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(file.Path));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            System.IO.File.GetUnixFileMode(dirs.DataDir));
    }

    [Fact]
    public async Task Concurrent_writers_never_lose_an_update()
    {
        using var dirs = new TempDirs();
        var writers = Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            // One instance per writer, as two CLI processes would have.
            var file = File(dirs);
            for (var n = 0; n < 10; n++)
            {
                file.Update(c => c with { Value = c.Value + 1, Names = [.. c.Names, $"w{i}-{n}"] });
            }
        })).ToList();

        await Task.WhenAll(writers).WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        var final = File(dirs).Read();
        Assert.Equal(80, final.Value);
        Assert.Equal(80, final.Names.Distinct().Count());
    }

    [Fact]
    public void A_lock_held_past_the_timeout_fails_the_update()
    {
        using var dirs = new TempDirs();
        var file = File(dirs) with { LockTimeout = TimeSpan.FromMilliseconds(200) };
        Directory.CreateDirectory(dirs.DataDir);
        using var held = new FileStream(file.Path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Assert.ThrowsAny<IOException>(() => file.Update(c => c with { Value = 1 }));
        Assert.False(System.IO.File.Exists(file.Path));
    }

    [Fact]
    public void An_unparsable_file_is_set_aside_read_as_empty_and_reported()
    {
        using var dirs = new TempDirs();
        var warnings = new List<string>();
        var file = File(dirs) with { OnWarning = warnings.Add };
        Directory.CreateDirectory(dirs.DataDir);
        System.IO.File.WriteAllText(file.Path, "{ not json");

        var read = file.Read();

        Assert.Equal(0, read.Value);
        Assert.False(System.IO.File.Exists(file.Path));
        var bad = Assert.Single(Directory.GetFiles(dirs.DataDir, "counter.json.bad-*"));
        Assert.Equal("{ not json", System.IO.File.ReadAllText(bad));
        Assert.Contains(bad, Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void An_unparsable_file_can_be_an_error_instead()
    {
        // credentials.json keeps its 0.4 behaviour: a broken file is an error, never set aside silently.
        using var dirs = new TempDirs();
        var file = File(dirs) with { OnInvalid = (path, ex) => new InvalidDataException(path, ex) };
        Directory.CreateDirectory(dirs.DataDir);
        System.IO.File.WriteAllText(file.Path, "{ not json");

        Assert.Throws<InvalidDataException>(() => file.Read());
        Assert.Throws<InvalidDataException>(() => file.Update(c => c));
        Assert.True(System.IO.File.Exists(file.Path));
    }

    [Fact]
    public void Unknown_properties_are_ignored()
    {
        using var dirs = new TempDirs();
        var file = File(dirs);
        Directory.CreateDirectory(dirs.DataDir);
        System.IO.File.WriteAllText(file.Path, """{"value":3,"names":[],"future":true}""");

        Assert.Equal(3, file.Read().Value);
    }
}
