using System.Diagnostics;

namespace AgentTeam.Distribution.Tests;

/// <summary>
/// Gating of the slow distribution tests (specs/003 R9), like the browser tests: the variable is <c>skip</c> → skipped
/// without trying; <c>require</c> → a missing tool is a failure; unset → try, and skip with the reason if the tool
/// cannot be used.
/// </summary>
public static class Gate
{
    public const string BinaryVariable = "AGENT_TEAM_DIST_TESTS";
    public const string DockerVariable = "AGENT_TEAM_DOCKER_TESTS";

    public static void Check(string variable, Func<string?> unavailableReason)
    {
        var mode = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(mode == "skip", $"{variable}=skip");
        var reason = unavailableReason();
        if (reason is null)
        {
            return;
        }
        Assert.True(mode != "require", $"{variable}=require but: {reason}");
        Assert.Skip(reason);
    }
}

/// <summary>Locates the repository and runs processes.</summary>
public static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AgentTeam.slnx")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("AgentTeam.slnx not found above " + AppContext.BaseDirectory);
    }

    public sealed record Result(int ExitCode, string Out, string Error, TimeSpan Elapsed);

    public static async Task<Result> RunAsync(string file, IEnumerable<string> args, string? cwd = null,
        IDictionary<string, string?>? env = null, bool cleanEnv = false, TimeSpan? timeout = null, string? stdin = null)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            WorkingDirectory = cwd ?? Root,
            UseShellExecute = false,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        if (cleanEnv)
        {
            psi.Environment.Clear();
        }
        foreach (var (k, v) in env ?? new Dictionary<string, string?>())
        {
            psi.Environment[k] = v;
        }
        var watch = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        if (stdin is not null)
        {
            await p.StandardInput.WriteAsync(stdin);
            p.StandardInput.Close();
        }
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(5));
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException($"{file} {string.Join(' ', args)} timed out");
        }
        return new Result(p.ExitCode, await outTask, await errTask, watch.Elapsed);
    }

    public static bool OnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(d => File.Exists(Path.Combine(d, tool)) || File.Exists(Path.Combine(d, tool + ".exe")));
}
