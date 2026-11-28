using System.CommandLine;
using System.Globalization;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Contratti condivisi versionati: `team contract publish/show/list/subscribe`.</summary>
public static class ContractCommands
{
    public static Command Build(CommandFactory f)
    {
        var contract = new Command("contract", "Contratti condivisi tra agenti (API, interfacce, formati)");
        contract.Add(Publish(f));
        contract.Add(Show(f));
        contract.Add(List(f));
        contract.Add(Subscribe(f));
        return contract;
    }

    private static Command Publish(CommandFactory f)
    {
        var name = new Argument<string>("nome") { Description = "Nome del contratto" };
        var file = new Argument<string>("file") { Description = "File con il contenuto della nuova versione" };
        var summary = new Option<string?>("--summary") { Description = "Cosa cambia in questa versione" };
        var command = f.Create("publish", "Pubblica una nuova versione di un contratto (gli iscritti vengono avvisati)", async (ctx, ct) =>
        {
            var path = Path.GetFullPath(ctx.Parse.GetValue(file)!, ctx.Env.CurrentDirectory);
            if (!File.Exists(path))
            {
                throw new CliException(ErrorCodes.ValidationError, $"File non trovato: {ctx.Parse.GetValue(file)} ({path}).", new() { ["field"] = "file" });
            }
            var content = await File.ReadAllTextAsync(path, ct);
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var v = await api.PublishContractAsync(project.Id, ctx.Parse.GetValue(name)!,
                    new PublishContractRequest { Content = content, Summary = ctx.Parse.GetValue(summary) }, ct);
                ctx.Printer.Result(v, () => ctx.Printer.Line($"Pubblicato {v.Name} v{v.Version}" + (v.Summary is null ? "." : $": {v.Summary}")));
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
        var name = new Argument<string>("nome") { Description = "Nome del contratto" };
        var version = new Option<int?>("--version") { Description = "Versione (default: l'ultima)" };
        var command = f.Create("show", "Mostra un contratto (ultima versione o --version n)", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var v = await api.GetContractAsync(project.Id, ctx.Parse.GetValue(name)!, ctx.Parse.GetValue(version), ct);
                ctx.Printer.Result(v, () =>
                {
                    var at = v.PublishedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                    ctx.Printer.Line($"# {v.Name} v{v.Version}  (di {v.PublishedBy}, {at})" + (v.Summary is null ? "" : $"  {v.Summary}"));
                    ctx.Printer.Line();
                    ctx.Printer.Line(v.Content.TrimEnd('\n'));
                });
            }
            return 0;
        });
        command.Add(name);
        command.Add(version);
        return command;
    }

    private static Command List(CommandFactory f) =>
        f.Create("list", "Elenca i contratti del progetto", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var contracts = await api.ListContractsAsync(project.Id, ct);
                ctx.Printer.Result(contracts, () =>
                {
                    if (contracts.Count == 0)
                    {
                        ctx.Printer.Line("Nessun contratto.");
                    }
                    foreach (var c in contracts)
                    {
                        var subscribers = c.Subscribers.Count == 0 ? "—" : string.Join(", ", c.Subscribers);
                        ctx.Printer.Line($"{c.Name,-24} v{c.LatestVersion,-4} owner={c.Owner}  iscritti: {subscribers}");
                    }
                });
            }
            return 0;
        });

    private static Command Subscribe(CommandFactory f)
    {
        var name = new Argument<string>("nome") { Description = "Nome del contratto" };
        var command = f.Create("subscribe", "Ricevi un messaggio a ogni nuova versione del contratto", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var contract = ctx.Parse.GetValue(name)!;
                await api.SubscribeContractAsync(project.Id, contract, ct);
                ctx.Printer.Result(new { contract, agent = ctx.Agent, subscribed = true },
                    () => ctx.Printer.Line($"{ctx.Agent} è iscritto al contratto {contract}."));
            }
            return 0;
        });
        command.Add(name);
        return command;
    }
}
