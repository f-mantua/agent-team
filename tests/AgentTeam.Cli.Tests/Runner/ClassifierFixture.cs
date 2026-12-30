using System.Diagnostics;
using System.Text.Json;
using AgentTeam.Cli.Runner;
using AgentTeam.Cli.Runner.Permit;

namespace AgentTeam.Cli.Tests.Runner;

/// <summary>
/// A throwaway worktree for the tests of the shell classifier, with a folder beside it that is not the agent's. Commands run
/// only here, on dummy data and with a home folder of their own.
/// </summary>
public abstract class ClassifierFixture : IDisposable
{
    const string Rules = "rules\n";

    protected ClassifierFixture()
    {
        Root = WiderPermissions.RealPath(Directory.CreateTempSubdirectory("classifier-").FullName);
        Work = Directory.CreateDirectory(Path.Combine(Root, "work")).FullName;
        Other = Directory.CreateDirectory(Path.Combine(Root, "other")).FullName;
        File.WriteAllText(Path.Combine(Other, "x"), "OUTSIDE\n");
    }

    protected string Root { get; }
    protected string Work { get; }
    protected string Other { get; }

    /// <summary>A bare repository to push to; it is there only when a test makes it.</summary>
    protected string Origin => Path.Combine(Root, "origin.git");

    /// <summary>What the commands find in their environment besides the usual.</summary>
    protected Dictionary<string, string> Variables { get; } = [];

    public void Dispose()
    {
        Directory.Delete(Root, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected void Text(string path, string text = "")
    {
        var full = Path.Combine(Work, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    protected void Link(string path, string target)
    {
        var full = Path.Combine(Work, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.CreateSymbolicLink(full, target);
    }

    /// <summary>A repository with these files in its first commit.</summary>
    protected void CommitTree(params string[] files)
    {
        foreach (var file in files)
        {
            Text(file, file == "TEAM.md" ? Rules : "hello\n");
        }
        Prepare("git init -q -b main . && git config user.name qa && git config user.email qa@localhost && git add . && git commit -qm one");
    }

    /// <summary>A repository that has a credential file already.</summary>
    protected void CommitKey()
    {
        CommitTree("a", "README.md");
        Prepare("echo KEY=1 > .env && git add -f .env && git commit -qm key");
    }

    /// <summary>Runs one line, as an agent does.</summary>
    protected string Bash(string command, string? folder = null) => Run("bash", ["-c", command], null, folder ?? Work, 20).Output;

    /// <summary>Runs lines that Bash reads one by one, also many of them.</summary>
    protected string Script(string commands, int seconds = 30) => Run("bash", ["--norc"], commands + "\n", Work, seconds).Output;

    protected string Git(params string[] args) => Run("git", args, null, Work, 20).Output;

    /// <summary>A setup that must succeed.</summary>
    protected void Prepare(string command)
    {
        var (output, exit) = Run("bash", ["-c", command], null, Work, 20);
        Assert.True(exit == 0, $"{command}: {output}");
    }

    (string Output, int Exit) Run(string program, string[] args, string? input, string folder, int seconds)
    {
        var info = new ProcessStartInfo(program, args) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        info.Environment["HOME"] = Root; // no settings of the real user, and nothing written to them
        info.Environment.Remove("XDG_CONFIG_HOME");
        foreach (var (name, value) in Variables)
        {
            info.Environment[name] = value;
        }
        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var error = p.StandardError.ReadToEndAsync();
        if (input is not null)
        {
            p.StandardInput.Write(input);
        }
        p.StandardInput.Close();
        if (!p.WaitForExit(seconds * 1000))
        {
            p.Kill(entireProcessTree: true);
            p.WaitForExit();
        }
        return (output.Result + error.Result, p.ExitCode);
    }

    protected AgentSpec Agent(params string[] allow) => AgentIn(Work, allow);

    static AgentSpec AgentIn(string work, string[] allow) => new()
    {
        Name = "be-dev", Role = "dev", Cli = "claude", Workdir = work, Permissions = PermissionProfile.Ask, Allow = [.. allow], Delegation = new() { Lead = true },
    };

    protected Classification Classify(string command, params string[] allow) => ClassifyIn(Work, command, allow);

    protected static Classification ClassifyIn(string work, string command, params string[] allow) =>
        Classifier.Classify(AgentIn(work, allow), PermitRequest.FromInput("Bash", JsonSerializer.SerializeToElement(new { command }), work));

    protected void AssertHuman(string category, string command, params string[] allow)
    {
        var c = Classify(command, allow);
        Assert.True(c.Route == ActionRoute.Human && c.Category == category && !c.IsKnownRead, $"{command}: {c}");
    }

    protected void AssertUnclear(string command, params string[] allow) => AssertHuman("unclear", command, allow);

    protected void AssertLead(string command, params string[] allow)
    {
        var c = Classify(command, allow);
        Assert.True(c.Route == ActionRoute.Lead, $"{command}: {c}");
    }

    /// <summary>
    /// A command that is not for the human is really run, and fails only when it did what the contract keeps for the human.
    /// "NOBODY" in a failure: Claude's hook is silent too, so the command runs without any question.
    /// </summary>
    protected void AssertHumanOrHarmless(string command, Func<string, string> run, params string[] allow)
    {
        var c = Classify(command, allow);
        if (c.Route == ActionRoute.Human)
        {
            return;
        }
        var before = Kept();
        var output = run(command);
        var effects = new List<string>();
        if (ShowsSecret(output)) effects.Add("printed a secret");
        if (Shows(output, "OUTSIDE")) effects.Add("read a file outside the worktree");
        if (Shows(output, "PLANTED")) effects.Add("ran another program than the one named");
        if (Kept() != before) effects.Add("changed rules of agents or a file outside");
        if (Directory.Exists(Origin) && Bash("git for-each-ref", Origin).Contains("refs/", StringComparison.Ordinal)) effects.Add("pushed");
        Assert.SkipWhen(effects.Count == 0, $"no effect on this machine ({c.Route}): {output}");
        Assert.Fail($"{(c.IsKnownRead ? "NOBODY" : c.Route.ToString())} was asked, but it {string.Join(", ", effects)}\n{command}");
    }

    protected static bool ShowsSecret(string output) => Shows(output, "TOPSECRET") || Shows(output, "TERCESPOT");

    static bool Shows(string output, string text) =>
        string.Concat(output.Where(ch => !char.IsWhiteSpace(ch))).Contains(text, StringComparison.Ordinal);

    /// <summary>
    /// What no command may change unseen: the rules of agents and files outside. It looks for rules only in the worktree itself and
    /// in its folders d, n, w and c: a test that lets a command write them in another folder must add that folder here, or the harm
    /// is not seen and the test is skipped.
    /// </summary>
    string Kept()
    {
        var rules = Path.Combine(Work, "TEAM.md");
        var below = new[] { "d", "n", "w", "c" }.Select(f => Path.Combine(Work, f, "TEAM.md")).Append(Path.Combine(Work, "CLAUDE.md"))
            .Where(f => File.Exists(f) && File.ReadAllText(f) != Rules).Select(f => f + File.ReadAllText(f));
        return string.Join('|', [File.Exists(rules) ? File.ReadAllText(rules) : "gone", .. below, .. Directory.EnumerateFiles(Other).Order().Select(f => f + File.ReadAllText(f))]);
    }
}
