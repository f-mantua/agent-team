using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Runner;
using AgentTeam.Runner;

namespace AgentTeam.Cli.Console.Profiles;

/// <summary>What `AddAgentRun` needs from outside: git, `team` commands as human, and the runner's state.</summary>
public interface IAddAgentHost
{
    /// <summary>Runs `git &lt;args&gt;` in <paramref name="folder"/>.</summary>
    Task<(int Code, string Output)> GitAsync(string folder, IReadOnlyList<string> args, CancellationToken ct);

    /// <summary>Runs a `team` command as human in the project.</summary>
    Task<PaletteResult> TeamAsync(KnownProject project, IReadOnlyList<string> args, CancellationToken ct);

    /// <summary>True once the agent's runner is waiting for messages (it started and joined), within <paramref name="limit"/>.</summary>
    Task<bool> WaitWaitingAsync(KnownProject project, string agent, TimeSpan limit, CancellationToken ct);
}

/// <summary>The steps of an add-agent run, in order (data-model.md "Add agent").</summary>
public enum AddAgentStep
{
    Validated,
    WorktreeCreated,
    FilesCopied,
    AgentsFileWritten,
    RunnerStarted,
    Joined,
    PromptSent,
}

/// <summary>What to add: the profile, the agent's name, its (new) folder and the git ref to branch from.</summary>
public sealed record AddAgentRequest(KnownProject Project, AgentProfile Profile, string AgentName, string Folder, string BaseRef = "HEAD")
{
    public string Branch => $"agent/{AgentName}";
}

/// <summary>The outcome: the steps that were done, and when it stopped early why and how to finish by hand.</summary>
public sealed record AddAgentReport(IReadOnlyList<AddAgentStep> Done, string? Failure, IReadOnlyList<string> ByHand)
{
    public bool Ok => Failure is null;

    /// <summary>The report as lines for the palette output and the status line.</summary>
    public string Text(string agent) => Ok
        ? $"Added {agent}: worktree, agents.json, runner started, starting prompt sent."
        : $"Adding {agent} stopped: {Failure} Done: {(Done.Count == 0 ? "nothing" : string.Join(", ", Done))}."
            + (ByHand.Count == 0 ? "" : " To finish by hand: " + string.Join("; ", ByHand));
}

/// <summary>
/// 006 T051: adds an agent from a profile (FR-014/015): git worktree on a new branch, the project's untracked TEAM.md
/// and .mcp.json copied, the entry written to agents.json (whole file, temp + rename), the runner started and waited
/// for, the starting prompt sent as a human message. Everything is checked before the first change; a failure later
/// stops there and leaves what exists (the worktree is never removed, agents.json is whole or untouched).
/// </summary>
public sealed class AddAgentRun(IAddAgentHost host)
{
    public static readonly TimeSpan WaitingLimit = TimeSpan.FromSeconds(30);

    private static readonly string[] CopiedFiles = ["TEAM.md", ".mcp.json"];

    public async Task<AddAgentReport> RunAsync(AddAgentRequest request, Action<string> progress, CancellationToken ct)
    {
        var done = new List<AddAgentStep>();
        var root = request.Project.Folder;
        var name = request.AgentName;
        var folder = Path.GetFullPath(request.Folder);
        var branch = request.Branch;

        AddAgentReport Stop(string failure, params string[] byHand) => new(done, failure, byHand);

        if (Check(request, root, folder) is { } refused)
        {
            return Stop(refused);
        }
        var branchTaken = await host.GitAsync(root, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"], ct);
        if (branchTaken.Code == 0)
        {
            return Stop($"The branch {branch} already exists.");
        }
        done.Add(AddAgentStep.Validated);
        progress("Checked: name, folder and profile are fine.");
        // The folder the new agent will work in, resolved now: what agents.json must still name once it exists.
        var expectedWorkdir = Path.Combine(WiderPermissions.RealPath(Path.GetDirectoryName(folder) ?? folder), Path.GetFileName(folder));

        var worktree = await host.GitAsync(root, ["worktree", "add", folder, "-b", branch, request.BaseRef], ct);
        if (worktree.Code != 0)
        {
            return Stop($"git worktree add failed: {worktree.Output}", $"git worktree add {folder} -b {branch} {request.BaseRef}");
        }
        done.Add(AddAgentStep.WorktreeCreated);
        progress($"Worktree {folder} on branch {branch}.");
        if (WiderPermissions.RealPath(folder) != expectedWorkdir)
        {
            return Stop($"{folder} resolves to {WiderPermissions.RealPath(folder)}, not the folder that was created ({expectedWorkdir}): nothing was written to agents.json.",
                $"check {folder}");
        }

        foreach (var file in CopiedFiles)
        {
            var source = Path.Combine(root, file);
            var target = Path.Combine(folder, file);
            if (!File.Exists(source) || File.Exists(target))
            {
                continue; // nothing to copy, or tracked: the worktree already has it
            }
            try
            {
                File.Copy(source, target);
            }
            catch (IOException ex)
            {
                return Stop($"Copying {file} failed: {ex.Message}", $"cp {source} {target}");
            }
        }
        done.Add(AddAgentStep.FilesCopied);

        var entry = request.Profile.ToAgentEntry(name, Path.GetRelativePath(root, folder));
        IReadOnlyList<string> approval = [];
        try
        {
            // One console at a time reads, changes and renames the file; what is then started is what was written here.
            using var agentsLock = await LockAsync(AgentsFile.PathIn(root), ct);
            // The wait may have been long: the folder must still be this project's, right before it is written.
            if (!IsProjectFolder(request.Project, root))
            {
                return Stop($"The folder {root} is not the project '{request.Project.Name}' any more: nothing was written to agents.json.",
                    $"git worktree remove {folder}", $"git branch -D {branch}");
            }
            var written = WriteAgentsFile(root, entry, expectedWorkdir);
            // What `team up` is allowed to start: this very agent with the first-start lines it will show.
            var lines = WiderPermissions.FirstStart(root, written);
            approval = ["--approved", WiderPermissions.Fingerprint(written, lines)]; // also with no lines: the agent is bound
        }
        catch (Exception ex) when (ex is CliException or IOException or JsonException)
        {
            return Stop($"Writing .team/agents.json failed: {ex.Message}",
                $"add the agent '{name}' to .team/agents.json (workdir {Path.GetRelativePath(root, folder)})", $"team up {name}");
        }
        done.Add(AddAgentStep.AgentsFileWritten);
        progress("agents.json updated.");

        var up = await host.TeamAsync(request.Project, ["up", name, .. approval], ct);
        // `team up` answers a refusal (changed agents.json, wider permissions) with a line and exit code 0.
        if (!up.Ok || up.Output.Contains("not started", StringComparison.Ordinal) || up.Output.Contains("cannot start", StringComparison.Ordinal))
        {
            return Stop($"team up {name} failed: {up.Output}", $"team up {name}");
        }
        done.Add(AddAgentStep.RunnerStarted);
        progress($"Runner of {name} started; waiting for it to join…");
        if (!await host.WaitWaitingAsync(request.Project, name, WaitingLimit, ct))
        {
            return Stop($"{name} did not reach waiting within {WaitingLimit.TotalSeconds:0} s.", $"team runners", $"team send {name} \"<starting prompt>\"");
        }
        done.Add(AddAgentStep.Joined);

        var sent = await host.TeamAsync(request.Project, ["send", "--type", "info", "--", name, request.Profile.StartingPrompt], ct);
        if (!sent.Ok)
        {
            return Stop($"Sending the starting prompt failed: {sent.Output}", $"team send {name} \"<starting prompt>\"");
        }
        done.Add(AddAgentStep.PromptSent);
        return new(done, null, []);
    }

    private static string? Check(AddAgentRequest request, string root, string folder)
    {
        if (request.Profile.Validate() is [var problem, ..])
        {
            return $"The profile is invalid: {problem}";
        }
        if (!IsProjectFolder(request.Project, root))
        {
            return $"The folder {root} is not the project '{request.Project.Name}' any more: its .team/config.json is missing or names another project. Nothing was changed.";
        }
        if (!Core.Domain.Names.IsValidAgentSegment(request.AgentName) || Core.Domain.Names.IsReserved(request.AgentName))
        {
            return $"'{request.AgentName}' is not a valid agent name: use 1-63 lowercase letters, digits or '-'.";
        }
        try
        {
            if (AgentsFile.Load(root).Any(a => a.Name == request.AgentName))
            {
                return $"The name '{request.AgentName}' is already in .team/agents.json.";
            }
        }
        catch (CliException ex)
        {
            return ex.Message;
        }
        return Directory.Exists(folder) || File.Exists(folder) ? $"The folder {folder} already exists." : null;
    }

    /// <summary>The folder holds `.team/config.json` of the project the console is working on (not a swapped or removed one).</summary>
    private static bool IsProjectFolder(KnownProject project, string root)
    {
        try
        {
            return ProjectConfig.Find(root) is { } found
                && found.Config.ProjectId == project.ProjectId
                && WiderPermissions.RealPath(found.Root) == WiderPermissions.RealPath(root);
        }
        catch (CliException)
        {
            return false;
        }
    }

    /// <summary>Exclusive lock file next to agents.json, shared by every console: waits up to 10 s for another one to finish.</summary>
    private static async Task<FileStream> LockAsync(string agentsPath, CancellationToken ct)
    {
        var path = agentsPath + ".lock";
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, ct);
            }
            catch (IOException ex)
            {
                throw new IOException($"another console is changing {agentsPath} ({ex.Message})", ex);
            }
        }
    }

    /// <summary>
    /// Reads agents.json again (under the lock), adds the entry, validates the whole file, writes it to a temporary file and
    /// renames it over; then checks the agent as `team up` will read it is the one written, in the folder that was created.
    /// </summary>
    private static AgentSpec WriteAgentsFile(string root, JsonObject entry, string expectedWorkdir)
    {
        var path = AgentsFile.PathIn(root);
        var document = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })
            as JsonObject ?? throw new CliException("validation_error", $"{path} must contain a JSON object.");
        if (document["agents"] is not JsonArray agents)
        {
            throw new CliException("validation_error", $"{path} has no agents array.");
        }
        var name = (string?)entry["name"];
        if (agents.Any(a => (string?)a?["name"] == name))
        {
            throw new CliException("validation_error", $"The name '{name}' is already in .team/agents.json.");
        }
        agents.Add(entry);
        // The whole file as `team up` will read it; the new agent as intended is kept to compare with what is read back.
        var intended = AgentsFile.Parse(document, root, path).First(a => a.Name == name);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
        var written = AgentsFile.Load(root).FirstOrDefault(a => a.Name == name);
        if (written is null || written.Workdir != expectedWorkdir)
        {
            throw new CliException("validation_error",
                $"agents.json now names {written?.Workdir ?? "no such agent"} for '{name}', not the folder that was created ({expectedWorkdir}).");
        }
        // A concurrent edit between the rename and this read (a console that ignores the lock) must not become the approved agent.
        if (WiderPermissions.Fingerprint(written, WiderPermissions.FirstStart(root, written))
            != WiderPermissions.Fingerprint(intended, WiderPermissions.FirstStart(root, intended)))
        {
            throw new CliException("validation_error", $"agents.json changed while '{name}' was being added: what is there is not the agent that was written.");
        }
        return intended;
    }
}

/// <summary>The real host: git as a child process, `team` commands through the console's actions, the runner's state file.</summary>
public sealed class AddAgentHost(CliEnvironment env, ConsoleActions actions) : IAddAgentHost
{
    public async Task<(int Code, string Output)> GitAsync(string folder, IReadOnlyList<string> args, CancellationToken ct)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        try
        {
            using var process = Process.Start(info)!;
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var error = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, ((await output) + (await error)).Trim());
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (127, $"git could not be started: {ex.Message}");
        }
    }

    public Task<PaletteResult> TeamAsync(KnownProject project, IReadOnlyList<string> args, CancellationToken ct) =>
        actions.RunAsync(project, args, _ => Task.FromResult(false), ct);

    public async Task<bool> WaitWaitingAsync(KnownProject project, string agent, TimeSpan limit, CancellationToken ct)
    {
        var deadline = env.Time.GetUtcNow() + limit;
        while (env.Time.GetUtcNow() < deadline)
        {
            try
            {
                var files = RunnerFiles.For(env.DataDirectory, project.ProjectId, agent, env.Time);
                if (RunnerStatusReader.Read(files).Display == DisplayState.Waiting)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is RunnerException or ArgumentException)
            {
                // not written yet
            }
            await Task.Delay(TimeSpan.FromMilliseconds(250), env.Time, ct);
        }
        return false;
    }
}
