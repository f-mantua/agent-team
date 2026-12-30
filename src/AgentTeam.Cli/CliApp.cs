using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using AgentTeam.Cli.Commands;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli;

/// <summary>Testable entry point of the `team` CLI: builds the commands and runs them in the given environment.</summary>
public static class CliApp
{
    public static string Version => BuildInfo.Version;

    public static async Task<int> RunAsync(string[] args, CliEnvironment env, CancellationToken ct = default)
    {
        // HOTFIX-005: agents' text reaches the human's terminal escaped (no control or bidi characters).
        var terminalOut = new TerminalWriter(env.Out);
        var terminalError = new TerminalWriter(env.Error);
        try
        {
            return await RunEscapedAsync(args, env with { Out = terminalOut, Error = terminalError }, ct);
        }
        finally
        {
            terminalOut.Flush();
            terminalError.Flush();
        }
    }

    static async Task<int> RunEscapedAsync(string[] args, CliEnvironment env, CancellationToken ct)
    {
        var globals = new GlobalOptions();
        var root = BuildRoot(env, globals);
        // No response files: "@all" and "@team" are addresses, not files to expand.
        var parse = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
        if (parse.Errors.Count > 0)
        {
            // No CommandContext here: reading options of a result with errors (e.g. a repeated --as) throws (HOTFIX-005).
            var printer = new Printer(env, args.Contains("--json", StringComparer.Ordinal));
            return printer.Error(new CliException(ErrorCodes.ValidationError,
                string.Join(" ", parse.Errors.Select(e => e.Message)) + " See `team --help`."));
        }
        if (parse.Action is SynchronousCommandLineAction)
        {
            // Help and version: static text, shown with the program name instead of RootName.
            using var buffer = new StringWriter();
            var exit = await parse.InvokeAsync(new InvocationConfiguration { Output = buffer, Error = env.Error }, ct);
            await env.Out.WriteAsync(buffer.ToString().Replace(RootName, ProgramName, StringComparison.Ordinal));
            return exit;
        }
        var config = new InvocationConfiguration
        {
            Output = env.Out,
            Error = env.Error,
            EnableDefaultExceptionHandler = false,
            // Ctrl+C cancels the commands' token; serve needs a few seconds to shut down.
            ProcessTerminationTimeout = ServeCommand.ShutdownTimeout,
        };
        return await parse.InvokeAsync(config, ct);
    }

    /// <summary>
    /// Internal name of the root command. It is not "team" (nor the executable name, as RootCommand would use):
    /// the installed tool is called `team` and has a `team` subcommand, and System.CommandLine does not allow
    /// a child with the same name as its parent. In the help it is shown as <see cref="ProgramName"/>.
    /// </summary>
    public const string RootName = "agent-team-cli";

    public const string ProgramName = "team";

    public static Command BuildRoot(CliEnvironment env) => BuildRoot(env, new GlobalOptions());

    private static Command BuildRoot(CliEnvironment env, GlobalOptions globals)
    {
        var root = new Command(RootName, "team: collaboration between AI agents from different CLIs (Agent Team).");
        var help = new HelpAction();
        root.Add(new HelpOption { Action = help, Recursive = true });
        root.Add(new VersionOption { Action = new PrintVersionAction() });
        globals.AddTo(root);
        root.SetAction(help.Invoke);

        var factory = new CommandFactory(env, globals);
        Command[] commands =
        [
            ServeCommand.Build(factory),
            AdminCommand.Build(factory),
            HealthCommand.Build(factory),
            InitCommand.Build(factory),
            .. ProjectCommands.Build(factory),
            .. AgentCommands.Build(factory),
            .. MessageCommands.Build(factory),
            WaitCommand.Build(factory),
            .. QuestionCommands.Build(factory),
            WatchCommand.Build(factory),
            .. TaskCommands.Build(factory),
            PullRequestCommands.Build(factory),
            ContractCommands.Build(factory),
            .. ReservationCommands.Build(factory),
            TeamCommands.Build(factory),
            PermissionCommands.Build(factory),
            PermitCommand.Build(factory),
            LogsCommand.Build(factory),
            AttachCommand.Build(factory),
            DoctorCommand.Build(factory),
            .. RunnerCommands.Build(factory),
            Console.ConsoleCommand.Build(factory),
        ];
        foreach (var command in commands)
        {
            root.Add(command);
        }
        return root;
    }

    private sealed class PrintVersionAction : SynchronousCommandLineAction
    {
        public override int Invoke(ParseResult parseResult)
        {
            parseResult.InvocationConfiguration.Output.WriteLine(Version);
            return 0;
        }
    }
}

/// <summary>Binds a command to its implementation, translating <see cref="CliException"/>s into output and an exit code.</summary>
public sealed class CommandFactory(CliEnvironment env, GlobalOptions globals)
{
    public CliEnvironment Env => env;

    public GlobalOptions Globals => globals;

    public Command Create(string name, string description, Func<CommandContext, CancellationToken, Task<int>> action)
    {
        var command = new Command(name, description);
        SetAction(command, action);
        return command;
    }

    public void SetAction(Command command, Func<CommandContext, CancellationToken, Task<int>> action) =>
        command.SetAction(async (parse, ct) =>
        {
            var context = new CommandContext(parse, env, globals);
            try
            {
                context.RequireOwnIdentity();
                return await action(context, ct);
            }
            catch (CliException ex)
            {
                return context.Printer.Error(ex);
            }
            catch (RunnerException ex)
            {
                return context.Printer.Error(new CliException(ex.Code, ex.Message, ex.Details));
            }
        });
}
