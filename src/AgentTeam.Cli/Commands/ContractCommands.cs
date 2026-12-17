using System.CommandLine;
using System.Globalization;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Versioned shared contracts: `team contract publish/show/list/subscribe`.</summary>
public static class ContractCommands
{
    public static Command Build(CommandFactory f)
    {
        var contract = new Command("contract", "Contracts shared between agents (APIs, interfaces, formats)");
        contract.Add(Publish(f));
        contract.Add(Show(f));
        contract.Add(List(f));
        contract.Add(Subscribe(f));
        return contract;
    }

    private static Command Publish(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Contract name" };
        var file = new Argument<string>("file") { Description = "File with the content of the new version" };
        var summary = new Option<string?>("--summary") { Description = "What changes in this version" };
        var command = f.Create("publish", "Publish a new version of a contract (subscribers are notified)", async (ctx, ct) =>
        {
            var path = Path.GetFullPath(ctx.Parse.GetValue(file)!, ctx.Env.CurrentDirectory);
            if (!File.Exists(path))
            {
                throw new CliException(ErrorCodes.ValidationError, $"File not found: {ctx.Parse.GetValue(file)} ({path}).", new() { ["field"] = "file" });
            }
            if (Config.Identity.InAgentSession(ctx.Env))
            {
                // HOTFIX-005 (7), PR #15 review 3: an agent publishes only what is in its working folder, never anything in
                // the data folder (credentials.json is not a contract), and reads the path it checked, links resolved.
                path = Runner.WiderPermissions.RealPath(path);
                var data = Runner.WiderPermissions.RealPath(ctx.Env.DataDirectory);
                if (Runner.WiderPermissions.IsInside(path, data))
                {
                    throw new CliException(ErrorCodes.ValidationError,
                        $"Inside an agent session `team contract publish` never reads files in the Agent Team data folder {data}: {path} is there.",
                        new() { ["field"] = "file" });
                }
                var folder = await WorkingFolderAsync(ctx, ct);
                if (!Runner.WiderPermissions.IsInside(path, folder))
                {
                    throw new CliException(ErrorCodes.ValidationError,
                        $"Inside an agent session `team contract publish` reads only files inside your working folder {folder}: {path} is not.",
                        new() { ["field"] = "file" });
                }
            }
            var content = await File.ReadAllTextAsync(path, ct);
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var v = await api.PublishContractAsync(project.Id, ctx.Parse.GetValue(name)!,
                    new PublishContractRequest { Content = content, Summary = ctx.Parse.GetValue(summary) }, ct);
                ctx.Printer.Result(v, () => ctx.Printer.Line($"Published {v.Name} v{v.Version}" + (v.Summary is null ? "." : $": {Printer.OneLine(v.Summary)}")));
            }
            return 0;
        });
        command.Add(name);
        command.Add(file);
        command.Add(summary);
        return command;
    }

    private static Command Show(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Contract name" };
        var version = new Option<int?>("--version") { Description = "Version (default: the latest)" };
        var raw = new Option<bool>("--raw") { Description = "Print only the content, exactly as published (for `> file`)" };
        var command = f.Create("show", "Show a contract (latest version or --version n)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var v = await api.GetContractAsync(project.Id, ctx.Parse.GetValue(name)!, ctx.Parse.GetValue(version), ct);
                if (ctx.Parse.GetValue(raw) && !ctx.Printer.IsJson)
                {
                    // T-22: the readable view indents the content; --raw gives the file back byte for byte.
                    ctx.Env.Out.Write(v.Content);
                    return 0;
                }
                ctx.Printer.Result(v, () =>
                {
                    var at = v.PublishedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    ctx.Printer.Line($"# {v.Name} v{v.Version}  (by {v.PublishedBy}, {at})" + (v.Summary is null ? "" : $"  {Printer.OneLine(v.Summary)}"));
                    ctx.Printer.Line();
                    // T-22, as task show (T-16): every line indented, so no content line can look like a message header.
                    ctx.Printer.Line(Printer.Indented(v.Content));
                });
            }
            return 0;
        });
        command.Add(name);
        command.Add(version);
        command.Add(raw);
        return command;
    }

    private static Command List(CommandFactory f) =>
        f.Create("list", "List the project's contracts", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var contracts = await api.ListContractsAsync(project.Id, ct);
                ctx.Printer.Result(contracts, () =>
                {
                    if (contracts.Count == 0)
                    {
                        ctx.Printer.Line("No contracts.");
                    }
                    foreach (var c in contracts)
                    {
                        var subscribers = c.Subscribers.Count == 0 ? "—" : string.Join(", ", c.Subscribers);
                        ctx.Printer.Line($"{c.Name,-24} v{c.LatestVersion,-4} owner={c.Owner}  subscribers: {subscribers}");
                    }
                });
            }
            return 0;
        });

    private static Command Subscribe(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Contract name" };
        var command = f.Create("subscribe", "Receive a message on every new version of the contract", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var contract = ctx.Parse.GetValue(name)!;
                await api.SubscribeContractAsync(project.Id, contract, ct);
                ctx.Printer.Result(new { contract, agent = ctx.Agent, subscribed = true },
                    () => ctx.Printer.Line($"{ctx.Agent} is subscribed to contract {contract}."));
            }
            return 0;
        });
        command.Add(name);
        return command;
    }

    /// <summary>
    /// The agent's working folder: its runner's workdir (agent.json), otherwise the root of the project folder (the one
    /// holding .team/config.json; PR #15 review 3: not the current folder, which follows a cd); no project folder, or
    /// one of another project, is refused (T-16).
    /// </summary>
    static async Task<string> WorkingFolderAsync(CommandContext ctx, CancellationToken ct)
    {
        if (ctx.Env.Variable(Runner.RunnerEnvironment.RunnerDir) is { Length: > 0 } dir
            && RunnerFiles.At(dir).ReadAgent() is { } runner)
        {
            return runner.Agent.Workdir;
        }
        // T-16 (PR #15 second pass): no fallback to the current folder, and the folder a cd reached must hold the
        // project this command acts on (--project, AGENT_TEAM_PROJECT or that same folder).
        if (ctx.Located is not { } found)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"Inside an agent session `team contract publish` needs your project folder: no project folder (.team/config.json) above {ctx.Env.CurrentDirectory}.",
                new() { ["field"] = "file" });
        }
        var project = await ctx.ResolveProjectAsync(ct);
        if (found.Config.ProjectId != project.Id)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"Inside an agent session `team contract publish` reads only files of your project folder: {found.Root} belongs to another project, not to {project.Name}.",
                new() { ["field"] = "file" });
        }
        return found.Root;
    }
}
