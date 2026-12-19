using System.CommandLine;
using AgentTeam.Cli.Runner;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>`team logs &lt;name&gt; [-f] [--raw] [--turns n]` (specs/005 contracts/cli.md, FR-019): the runner's log, readable.</summary>
public static class LogsCommand
{
    public static Command Build(CommandFactory f)
    {
        var name = new Argument<string>("name") { Description = "Agent whose runner log to show" };
        var follow = new Option<bool>("--follow", "-f") { Description = "Keep printing new lines until Ctrl+C" };
        var raw = new Option<bool>("--raw") { Description = "Print the recorded JSON lines (full CLI arguments and output)" };
        var turns = new Option<int>("--turns") { Description = "How many of the last turns to show (default 1)", DefaultValueFactory = _ => 1 };
        var command = f.Create("logs", "Show an agent's runner log: events and each turn's CLI output, one readable line each", async (ctx, ct) =>
        {
            var count = ctx.Parse.GetValue(turns);
            if (count < 1)
            {
                throw new CliException(ErrorCodes.ValidationError, "--turns must be at least 1.", new() { ["field"] = "turns" });
            }
            var agent = ctx.Parse.GetValue(name)!;
            // HOTFIX-005: an agent reads its own runner log only.
            if (Config.Identity.InAgentSession(ctx.Env) && !string.Equals(agent.Trim(), ctx.Agent, StringComparison.OrdinalIgnoreCase))
            {
                ctx.RefuseInsideAgentSession($"logs {agent}", "an agent reads only its own log");
            }
            var project = await ctx.ResolveProjectAsync(ct);
            RunnerFiles files;
            try
            {
                files = RunnerFiles.For(ctx.Env.DataDirectory, project.Id, agent, ctx.Env.Time);
            }
            catch (ArgumentException ex)
            {
                throw new CliException(ErrorCodes.ValidationError, ex.Message, new() { ["field"] = "name" });
            }
            if (CliOf(files) is null && files.LogFiles().Count == 0)
            {
                throw new CliException(ErrorCodes.AgentNotFound,
                    $"No runner for '{agent}' in project '{project.Name}': start one with `team up {agent}`.", new() { ["agent"] = agent });
            }
            var describeCli = DescribeCli(files);
            var showRaw = ctx.Parse.GetValue(raw);
            void Print(string line)
            {
                if (showRaw)
                {
                    ctx.Printer.Line(line);
                }
                else if (RunnerEventText.Format(line, describeCli) is { } text)
                {
                    ctx.Printer.Line(text);
                }
            }

            var log = new RunnerLog(files);
            foreach (var line in log.ReadLastTurns(count))
            {
                Print(line);
            }
            if (!ctx.Parse.GetValue(follow))
            {
                return 0;
            }
            try
            {
                while (true)
                {
                    await Task.Delay(ctx.Env.PollInterval, ctx.Env.Time, ct);
                    foreach (var line in log.ReadNew())
                    {
                        Print(line);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return 0;
            }
        });
        command.Add(name);
        command.Add(follow);
        command.Add(raw);
        command.Add(turns);
        return command;
    }

    /// <summary>The adapter's description of a CLI output line for this runner's CLI; null when the CLI is not known.</summary>
    public static Func<string, string?>? DescribeCli(RunnerFiles files) =>
        CliOf(files) is { } cli && Adapters.Find(cli) is { } adapter ? adapter.Describe : null;

    private static string? CliOf(RunnerFiles files) => files.ReadState()?.Cli ?? files.ReadAgent()?.Agent.Cli;
}
