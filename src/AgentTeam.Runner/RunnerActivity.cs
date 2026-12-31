namespace AgentTeam.Runner;

public sealed partial record RunnerFiles
{
    // Attach can start and finish within one inbox wait. Only the runner writes state.json.
    private sealed record Detach(DateTimeOffset EndedAt);
    private string DetachPath => Path.Combine(Directory, "detach.json");

    public void RecordDetach(DateTimeOffset endedAt) => Write(DetachPath, new Detach(endedAt));

    public DateTimeOffset? LastDetach()
    {
        try { return Read<Detach>(DetachPath)?.EndedAt; }
        catch (RunnerException) { return null; }
    }
}
