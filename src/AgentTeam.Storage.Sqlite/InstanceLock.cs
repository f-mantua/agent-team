using AgentTeam.Core;

namespace AgentTeam.Storage.Sqlite;

/// <summary>
/// `server.lock` in the data folder: a running server holds it shared, offline recovery (`team admin reset-human`) holds it
/// alone. The system releases it when the process ends, so a crash leaves nothing to clean up. It also works between
/// containers sharing the Compose volume.
/// </summary>
public static class InstanceLock
{
    public const string FileName = "server.lock";

    /// <summary>Held while the server runs; <see cref="IOException"/> during an offline recovery.</summary>
    public static IDisposable Serve(string dataDir) => Open(dataDir, FileAccess.Read, FileShare.Read);

    /// <summary>Held during an offline recovery; <see cref="IOException"/> while a server runs on the folder.</summary>
    public static IDisposable Recover(string dataDir) => Open(dataDir, FileAccess.ReadWrite, FileShare.None);

    private static FileStream Open(string dataDir, FileAccess access, FileShare share) =>
        FilePermissions.OpenLock(Path.Combine(dataDir, FileName), access, share);
}
