namespace AgentTeam.Storage.Sqlite.Tests;

/// <summary>Cartella dati temporanea e univoca per un test, cancellata alla fine.</summary>
public sealed class TempDataDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "agent-team-tests", Guid.NewGuid().ToString("N"));

    public string DatabasePath => System.IO.Path.Combine(Path, "team.db");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
            // best effort: la cartella temporanea verrà ripulita dal sistema
        }
    }
}
