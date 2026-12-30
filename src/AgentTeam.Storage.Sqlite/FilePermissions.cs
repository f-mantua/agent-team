namespace AgentTeam.Storage.Sqlite;

/// <summary>Owner-only permissions for the instance data (security review, A02). No-op on Windows (per-user ACLs).</summary>
public static class FilePermissions
{
    private const UnixFileMode Folder = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode File = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>Creates the folder if needed and makes it accessible to its owner only.</summary>
    public static void OwnerOnlyFolder(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, Folder);
        Apply(path, Folder);
    }

    /// <summary>Makes the existing files readable and writable by their owner only.</summary>
    public static void OwnerOnlyFiles(params string[] paths)
    {
        foreach (var path in paths.Where(System.IO.File.Exists))
        {
            Apply(path, File);
        }
    }

    public static FileStream OpenLock(string path, FileAccess access, FileShare share) =>
        OpenPrivate(path, new() { Mode = FileMode.OpenOrCreate, Access = access, Share = share });

    /// <summary>Apply the private mode at creation, before writing any sensitive content.</summary>
    public static FileStream CreatePrivate(string path, FileShare share = FileShare.Read, FileOptions options = FileOptions.None) =>
        OpenPrivate(path, new() { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = share, Options = options });

    private static FileStream OpenPrivate(string path, FileStreamOptions options)
    {
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = File;
        return new FileStream(path, options);
    }

    private static void Apply(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        try
        {
            System.IO.File.SetUnixFileMode(path, mode);
        }
        catch (UnauthorizedAccessException)
        {
            // Not the owner (e.g. a shared folder given with --data-dir): leave it as it is.
        }
    }
}
