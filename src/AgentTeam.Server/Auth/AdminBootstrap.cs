using AgentTeam.Core;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Auth;

/// <summary>Verify the private owner files before Kestrel accepts requests.</summary>
internal sealed class AdminBootstrap(TeamCore core, ServerOptions options) : IHostedService, IDisposable
{
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private IDisposable? running;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(options.DataDir);
        // Until the host is disposed: offline recovery refuses to run beside a server.
        running = AgentTeam.Storage.Sqlite.InstanceLock.Serve(options.DataDir);
        var token = Path.Combine(options.DataDir, "admin.token");
        var origin = Path.Combine(options.DataDir, "admin.origin");
        string? Read()
        {
            foreach (var path in new[] { origin, token })
            {
                if (!File.Exists(path) || new FileInfo(path).LinkTarget != null ||
                    (!OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != Private)) return null;
            }
            return File.ReadAllText(origin) == options.Url ? File.ReadAllText(token) : null;
        }
        void Publish(string value)
        {
            // An incomplete pair cannot be used by the CLI. Publish the binding last.
            File.Delete(origin);
            WritePrivate(token, value);
            WritePrivate(origin, options.Url);
        }
        return core.Admission.BootstrapAsync(Read, Publish, cancellationToken);
    }

    internal static void PersistRenewal(ServerOptions options, string value)
    {
        var path = Path.Combine(options.DataDir, "admin.token");
        WritePrivate(path, value);
        if (File.ReadAllText(path) != value || File.ReadAllText(Path.Combine(options.DataDir, "admin.origin")) != options.Url)
            throw new IOException("Could not verify the renewed administrator binding.");
    }

    private static void WritePrivate(string path, string value)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N");
        var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = Private;
        try
        {
            using (var file = new FileStream(temp, settings))
            {
                file.Write(System.Text.Encoding.UTF8.GetBytes(value));
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() => running?.Dispose();
}
