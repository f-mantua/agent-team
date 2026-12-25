using System.CommandLine;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Config;
using AgentTeam.Cli.Console.Model;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Console;

/// <summary>`team console [--add &lt;folder&gt;]` (006 contracts/cli.md): the human's full-screen console.</summary>
public static class ConsoleCommand
{
    public const string NeedsTerminal = "team console needs a terminal: run it in an interactive terminal, without redirecting its input or output.";

    public static Command Build(CommandFactory f)
    {
        var add = new Option<string?>("--add") { Description = "Register the project of <folder> for the console, without opening it" };
        add.HelpName = "folder";
        var globals = f.Globals;
        var command = f.Create("console", "Open the team console: all your projects, their agents, board and questions", async (ctx, ct) =>
        {
            ctx.RefuseInsideAgentSession("console", "only the human starts runners");
            RefuseGlobalOptions(ctx, globals);
            var known = new KnownProjects(ctx.Env.DataDirectory, ctx.Env.Time, text => ctx.Env.Error.WriteLine($"warning: {text}"));
            if (ctx.Parse.GetValue(add) is { } folder)
            {
                var entry = Add(ctx, known, folder);
                ctx.Printer.Line($"Added project {entry.Name} ({entry.Folder}).");
                return 0;
            }
            if (!ctx.Env.InputIsTerminal || !ctx.Env.OutputIsTerminal)
            {
                throw new CliException(ErrorCodes.ValidationError, NeedsTerminal);
            }
            var model = new ConsoleModel();
            // First launch (no projects.json yet): discover the projects of the runners even inside a project folder,
            // which would otherwise create the file with that one project and hide the others (finding 1).
            if (!known.Exists)
            {
                known.Discover();
            }
            if (ctx.Located is { } here)
            {
                ctx.RememberProject(here.Config, here.Root);
            }
            model.SetProjects(known.List());
            if (ctx.Located is { } opened && model.Find(opened.Config.ProjectId) is not null)
            {
                model.View = new ConsoleView.Project(opened.Config.ProjectId, ProjectPane.Agents);
            }
            try
            {
                return await ctx.Env.RunConsole(new ConsoleStart(ctx.Env, model), ct);
            }
            catch (Exception ex) when (ex is not (CliException or OperationCanceledException))
            {
                // The host restored the terminal before the error left it.
                throw new CliException(ErrorCodes.InternalError, $"team console failed: {ex.Message}");
            }
        });
        command.Add(add);
        return command;
    }

    private static void RefuseGlobalOptions(CommandContext ctx, GlobalOptions globals)
    {
        foreach (var option in (Option[])[globals.Json, globals.As, globals.Project, globals.Server])
        {
            if (ctx.Parse.GetResult(option) is { Implicit: false })
            {
                throw new CliException(ErrorCodes.ValidationError,
                    $"{option.Name} is not available for `team console`: it runs as human and switches projects itself.",
                    new() { ["field"] = option.Name.TrimStart('-') });
            }
        }
    }

    private static KnownProject Add(CommandContext ctx, KnownProjects known, string folder)
    {
        var path = Path.GetFullPath(Path.Combine(ctx.Env.CurrentDirectory, folder));
        if (!Directory.Exists(path))
        {
            throw new CliException(ErrorCodes.ValidationError, $"Folder {path} not found.", new() { ["field"] = "add" });
        }
        if (ProjectConfig.Find(path) is not { } found)
        {
            throw new CliException(ErrorCodes.ValidationError,
                $"No .team/config.json in {path} or its parent folders: run `team init` there first.", new() { ["field"] = "add" });
        }
        if (ctx.Credentials.Get(found.Config.ProjectId, Identity.Human, found.Config.Server) is null)
        {
            throw new CliException(ErrorCodes.Unauthorized,
                $"No human token for project '{found.Config.Name}' on this machine: the console opens only projects you initialized here.");
        }
        return known.Upsert(found.Config, found.Root);
    }
}
