namespace AgentTeam.FakeCli;

/// <summary>Puts the fake CLI on a temporary PATH as `claude` / `copilot`.</summary>
public sealed class FakeCliPath : IDisposable
{
    private FakeCliPath()
    {
    }

    public string Directory { get; } = "";
    public string LogFile { get; } = "";
    public string PathVariable { get; } = "";
    public IReadOnlyDictionary<string, string> Environment { get; } = new Dictionary<string, string>();

    public static FakeCliPath Create(params string[] clis) => throw new NotImplementedException(string.Join(',', clis));

    public string ExecutablePath(string cli) => throw new NotImplementedException(cli);

    public IReadOnlyList<FakeCliRecord> ReadLog() => throw new NotImplementedException();

    public void Dispose()
    {
    }
}

/// <summary>One line of the FAKE_CLI_LOG file.</summary>
public sealed record FakeCliRecord
{
    public string Event { get; init; } = "";
    public string Cli { get; init; } = "";
    public IReadOnlyList<string> Argv { get; init; } = [];
    public string Cwd { get; init; } = "";
    public IReadOnlyDictionary<string, string?> Env { get; init; } = new Dictionary<string, string?>();
    public int Pid { get; init; }
    public int? ExitCode { get; init; }
    public string? Stdout { get; init; }
    public string? Stderr { get; init; }
    public IReadOnlyList<string>? ExecArgv { get; init; }
    public int? ExecPid { get; init; }
}
