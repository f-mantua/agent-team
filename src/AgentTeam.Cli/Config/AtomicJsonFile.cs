using System.Globalization;
using System.Text.Json;

namespace AgentTeam.Cli.Config;

/// <summary>
/// A JSON file of the data folder shared by every CLI process (credentials.json, projects.json, profiles.json; 006
/// T010, extracted from <see cref="CredentialStore"/>). Updates are read-modify-write under an exclusive lock file
/// (<c>&lt;file&gt;.lock</c>), written to a unique owner-only temporary file, then renamed over the file atomically.
/// Reads take no lock: a rename is atomic, so a reader sees the old or the new file, never half of one.
/// </summary>
public sealed record AtomicJsonFile<T>(string Path, Func<T> Empty) where T : class
{
    /// <summary>How long an update waits for the lock before it fails with an <see cref="IOException"/>.</summary>
    public TimeSpan LockTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public JsonSerializerOptions Options { get; init; } = JsonFiles.Options;

    /// <summary>
    /// What an unparsable file becomes. Null (the default): it is renamed <c>&lt;file&gt;.bad-&lt;UTC&gt;</c>, read as
    /// <see cref="Empty"/> and reported through <see cref="OnWarning"/>. Otherwise the returned exception is thrown and
    /// the file is left alone.
    /// </summary>
    public Func<string, JsonException, Exception>? OnInvalid { get; init; }

    public Action<string>? OnWarning { get; init; }

    private string Folder => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!;

    public T Read()
    {
        string text;
        try
        {
            text = File.ReadAllText(Path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Empty();
        }
        try
        {
            return JsonSerializer.Deserialize<T>(text, Options) ?? Empty();
        }
        catch (JsonException ex)
        {
            if (OnInvalid is { } invalid)
            {
                throw invalid(Path, ex);
            }
            return SetAside(ex);
        }
    }

    /// <summary>Applies <paramref name="change"/> to the current content under the lock and writes the result.</summary>
    public T Update(Func<T, T> change)
    {
        AgentTeam.Storage.Sqlite.FilePermissions.OwnerOnlyFolder(Folder);
        using var gate = AcquireLock();
        var updated = change(Read());
        Write(updated);
        return updated;
    }

    private void Write(T value)
    {
        var temp = System.IO.Path.Combine(Folder, $".{System.IO.Path.GetFileName(Path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var stream = new FileStream(temp, options))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(JsonSerializer.Serialize(value, Options) + "\n");
            }
            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private T SetAside(JsonException ex)
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture);
        var bad = $"{Path}.bad-{stamp}";
        try
        {
            File.Move(Path, bad);
            OnWarning?.Invoke($"{Path} could not be read ({ex.Message}); it was moved to {bad} and is treated as empty.");
        }
        catch (IOException)
        {
            // Another process set it aside first: the file is gone or replaced; empty is still right for this read.
            OnWarning?.Invoke($"{Path} could not be read ({ex.Message}); it is treated as empty.");
        }
        return Empty();
    }

    private FileStream AcquireLock()
    {
        var path = Path + ".lock";
        var deadline = DateTime.UtcNow + LockTimeout;
        while (true)
        {
            try
            {
                return AgentTeam.Storage.Sqlite.FilePermissions.OpenLock(path, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Random.Shared.Next(5, 25));
            }
        }
    }
}
