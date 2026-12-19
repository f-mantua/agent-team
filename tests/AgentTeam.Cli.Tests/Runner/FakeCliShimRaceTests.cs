using System.Diagnostics;
using AgentTeam.FakeCli;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// T-32: 'Text file busy' (ETXTBSY) starting a freshly written shim. Another thread's Process.Start forks while the shim's
/// write handle is open; until that child execs it holds the handle, and executing the shim fails. Created shims must be
/// startable at once, however busy the rest of the process is.
/// </summary>
public sealed class FakeCliShimRaceTests
{
    [Fact]
    public async Task A_new_shim_starts_at_once_while_other_threads_start_processes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "ETXTBSY is a Unix behaviour");
        using var stop = new CancellationTokenSource();
        var hammers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                using var p = Process.Start(new ProcessStartInfo("/bin/true") { RedirectStandardOutput = true, UseShellExecute = false })!;
                p.WaitForExit();
            }
        })).ToList();

        var failures = new List<string>();
        try
        {
            for (var i = 0; i < 150; i++)
            {
                using var fake = FakeCliPath.Create("claude");
                try
                {
                    using var shim = Process.Start(new ProcessStartInfo(fake.ExecutablePath("claude"))
                    {
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        Environment = { [FakeCliPath.ShimProbeVariable] = "1" },
                    })!;
                    shim.WaitForExit();
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    failures.Add(ex.Message);
                }
            }
        }
        finally
        {
            stop.Cancel();
            await Task.WhenAll(hammers);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of 150 shims failed to start: {failures.FirstOrDefault()}");
    }
}
