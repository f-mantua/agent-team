using AgentTeam.Core;
using Microsoft.Extensions.Hosting;

namespace AgentTeam.Server.Auth;

/// <summary>Provision the owner once, before Kestrel accepts requests.</summary>
internal sealed class AdminBootstrap(TeamCore core, ServerOptions options) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (await core.Admission.BootstrapAsync(cancellationToken) is not { } token) return;
        Directory.CreateDirectory(options.DataDir);
        WritePrivate(Path.Combine(options.DataDir, "admin.token"), token);
        WritePrivate(Path.Combine(options.DataDir, "admin.origin"), options.Url);
    }

    private static void WritePrivate(string path, string value)
    {
        var settings = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var output = new StreamWriter(path, settings);
        output.Write(value);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
