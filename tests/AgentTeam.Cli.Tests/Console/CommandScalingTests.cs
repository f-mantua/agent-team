using System.Runtime.InteropServices;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Runner;
using static AgentTeam.Cli.Tests.Console.ActivityLogFixture;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace AgentTeam.Cli.Tests.Console;

public sealed class CommandScalingTests
{
    static RunnerFiles Prepare(TempDirs dirs, string command, string output)
    {
        var files = Create(dirs, "claude");
        files.LogCli(1, Use("Bash", "command", command), stderr: false);
        files.LogCli(1, Result(output), stderr: false);
        return files;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Timespec
    {
        public long Seconds;
        public long Nanoseconds;
    }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    static extern int ClockGetTime(int clock, out Timespec value);

    // Poll is synchronous. Count only its thread's CPU time, excluding scheduler stalls and other tests.
    static TimeSpan Timestamp()
    {
        if (Environment.Is64BitProcess && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()))
        {
            int threadCpuClock = OperatingSystem.IsLinux() ? 3 : 16;
            Assert.Equal(0, ClockGetTime(threadCpuClock, out var value));
            return TimeSpan.FromSeconds(value.Seconds) + TimeSpan.FromTicks(value.Nanoseconds / 100);
        }
        return Stopwatch.GetElapsedTime(0);
    }

    static TimeSpan Measure(RunnerFiles files)
    {
        var log = new AgentLog(files);
        var start = Timestamp();
        Assert.True(log.Poll());
        return Timestamp() - start;
    }

    static void CheckScaling(string part, bool command)
    {
        using var small = new TempDirs();
        using var large = new TempDirs();
        RunnerFiles Sample(TempDirs dirs, int size)
        {
            var text = string.Concat(Enumerable.Repeat(part, size / part.Length));
            return command ? Prepare(dirs, "dotnet " + text, "ok") : Prepare(dirs, "dotnet test", text);
        }

        var half = Sample(small, 100_000);
        var full = Sample(large, 200_000);
        // A collection or compilation can hit either size. Compare the fastest polls at each size,
        // collecting more samples if the first three suggest growth near the quadratic 4x.
        // Ratios of short polls are noisy. Only flag growth that can stall the console.
        static bool Responsive(TimeSpan half, TimeSpan full) => full <= TimeSpan.FromMilliseconds(100) || full < half * 3.5;
        var kind = command ? "command" : "output";
        var baseline = TimeSpan.MaxValue;
        var elapsed = TimeSpan.MaxValue;
        for (var i = 0; i < 9; i++)
        {
            var a = Measure(half);
            var b = Measure(full);
            TestContext.Current.TestOutputHelper!.WriteLine($"{kind} 100 KB {a} 200 KB {b}");
            if (a < baseline) baseline = a;
            if (b < elapsed) elapsed = b;
            if (elapsed <= TimeSpan.FromMilliseconds(100) || (i >= 2 && Responsive(baseline, elapsed))) break;
        }
        Assert.True(Responsive(baseline, elapsed), $"{kind} fastest polls at 100 KB {baseline} and 200 KB {elapsed}");
    }

    [Theory]
    [InlineData("a=b ")]
    [InlineData("-a b ")]
    [InlineData("-a ")]
    [InlineData(" ")]
    [InlineData("a/")]
    [InlineData("a-a.")]
    [InlineData("'")]
    [InlineData("\"")]
    [InlineData("\\")]
    [InlineData("\\\"")]
    [InlineData("python -m ")]
    [InlineData("\n   ")]
    [InlineData("(")]
    [InlineData("dotnet ")]
    [InlineData("test.")]
    [InlineData("1 passed ")]
    [InlineData("Passed: 1, ")]
    public void Doubling_command_or_output_size_keeps_console_work_below_quadratic_growth(string part)
    {
        CheckScaling(part, command: true);
        CheckScaling(part, command: false);
    }

    [Theory]
    [InlineData("cd a &&\n  dotnet test", true)]
    [InlineData("cd a && \\\n  dotnet test", true)]
    [InlineData("(cd a; pytest -q)", true)]
    [InlineData("FOO=\"a b\" dotnet test", true)]
    [InlineData("timeout 60 dotnet test", true)]
    [InlineData("npm --prefix web run test", true)]
    [InlineData("dotnet build -c Release && dotnet test --no-build", true)]
    [InlineData("python -m pytest", true)]
    [InlineData("dotnet build; ls test", false)]
    [InlineData("echo 'a\ndotnet test\n'", false)]
    [InlineData("git log --grep pytest", false)]
    public void The_faster_search_still_knows_a_test_command(string command, bool tests)
    {
        using var dirs = new TempDirs();
        var log = new AgentLog(Prepare(dirs, command, "==== 5 passed in 0.12s ===="));
        log.Poll();
        Assert.Equal(tests, log.Activities[^1].Kind == ActivityKind.Tests);
    }
}
