namespace AgentTeam.Cli.Runner;

public static class ExecutableLocator
{
    public static string? Find(string name, string? pathVariable, string? pathExt = null, bool? windows = null) => throw new NotImplementedException();

    public static Task<string?> ReadVersionAsync(string executable, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct) =>
        throw new NotImplementedException();
}
