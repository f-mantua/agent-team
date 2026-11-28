using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.Reflection;
using AgentTeam.Cli.Commands;
using AgentTeam.Contracts;

namespace AgentTeam.Cli;

/// <summary>Punto d'ingresso testabile della CLI `team`: costruisce i comandi e li esegue nell'ambiente dato.</summary>
public static class CliApp
{
    public static string Version { get; } =
        typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(CliApp).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static async Task<int> RunAsync(string[] args, CliEnvironment env, CancellationToken ct = default)
    {
        var globals = new GlobalOptions();
        var root = BuildRoot(env, globals);
        // Niente response file: "@all" e "@team" sono indirizzi, non file da espandere.
        var parse = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
        if (parse.Errors.Count > 0)
        {
            var context = new CommandContext(parse, env, globals);
            return context.Printer.Error(new CliException(ErrorCodes.ValidationError,
                string.Join(" ", parse.Errors.Select(e => e.Message)) + " Vedi `team --help`."));
        }
        if (parse.Action is SynchronousCommandLineAction)
        {
            // Help e versione: testo statico, mostrato con il nome del programma al posto di RootName.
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
            // Ctrl+C annulla il token dei comandi; serve ha bisogno di qualche secondo per chiudere.
            ProcessTerminationTimeout = ServeCommand.ShutdownTimeout,
        };
        return await parse.InvokeAsync(config, ct);
    }

    /// <summary>
    /// Nome interno del comando radice. Non è "team" (né il nome dell'eseguibile, come farebbe RootCommand):
    /// il tool installato si chiama `team` e ha un sottocomando `team`, e System.CommandLine non ammette
    /// un figlio con lo stesso nome del padre. Nell'help viene mostrato come <see cref="ProgramName"/>.
    /// </summary>
    public const string RootName = "agent-team-cli";

    public const string ProgramName = "team";

    public static Command BuildRoot(CliEnvironment env) => BuildRoot(env, new GlobalOptions());

    private static Command BuildRoot(CliEnvironment env, GlobalOptions globals)
    {
        var root = new Command(RootName, "team: collaborazione tra agenti AI di CLI diverse (Agent Team).");
        var help = new HelpAction();
        root.Add(new HelpOption { Action = help, Recursive = true });
        root.Add(new VersionOption { Action = new PrintVersionAction() });
        globals.AddTo(root);
        root.SetAction(help.Invoke);

        var factory = new CommandFactory(env, globals);
        Command[] commands =
        [
            ServeCommand.Build(factory),
            InitCommand.Build(factory),
            .. ProjectCommands.Build(factory),
            .. AgentCommands.Build(factory),
            .. MessageCommands.Build(factory),
            WaitCommand.Build(factory),
            .. QuestionCommands.Build(factory),
            WatchCommand.Build(factory),
            .. TaskCommands.Build(factory),
            ContractCommands.Build(factory),
            .. ReservationCommands.Build(factory),
            TeamCommands.Build(factory),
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

/// <summary>Collega un comando alla sua implementazione, traducendo le <see cref="CliException"/> in output ed exit code.</summary>
public sealed class CommandFactory(CliEnvironment env, GlobalOptions globals)
{
    public CliEnvironment Env => env;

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
                return await action(context, ct);
            }
            catch (CliException ex)
            {
                return context.Printer.Error(ex);
            }
        });
}
