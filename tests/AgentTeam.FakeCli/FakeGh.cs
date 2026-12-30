namespace AgentTeam.FakeCli;

/// <summary>
/// A `gh` for `team pr check` that prints the answers given for each pull request number, and never contacts GitHub. The
/// answers come from <see cref="GhAnswers"/>. Unix only: the check refuses the batch
/// file that would be needed on Windows.
/// </summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class FakeGh : IDisposable
{
    private readonly string root = System.IO.Directory.CreateTempSubdirectory("agent-team-fakegh-").FullName;

    public FakeGh()
    {
        Directory = System.IO.Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
        // The last argument is repos/{owner}/{repo}/pulls/{number}.
        FakeCliPath.WriteScript(Path.Combine(Directory, "gh"), $$"""
            cd {{FakeCliPath.Quote(root)}} || exit 9
            echo "$* prompt=$GH_PROMPT_DISABLED color=$NO_COLOR debug=$GH_DEBUG" >> calls
            for last; do :; done
            number=${last##*/}
            [ -f "$number.out" ] || exit 9
            cat "$number.out"
            cat "$number.err" >&2
            exit "$(cat "$number.code")"

            """.ReplaceLineEndings("\n"));
    }

    /// <summary>Folder to use as PATH.</summary>
    public string Directory { get; }

    /// <summary>One line for each start: its arguments and the variables that matter.</summary>
    public IReadOnlyList<string> Calls => File.Exists(Path.Combine(root, "calls")) ? File.ReadAllLines(Path.Combine(root, "calls")) : [];

    public void Answer(int number, string output, string error = "", int exitCode = 0)
    {
        File.WriteAllText(Path.Combine(root, number + ".out"), output);
        File.WriteAllText(Path.Combine(root, number + ".err"), error);
        File.WriteAllText(Path.Combine(root, number + ".code"), exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public void Dispose()
    {
        try
        {
            System.IO.Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
