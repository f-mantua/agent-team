using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>Prenotazione di file: `team reserve`, `team release`, `team reservations`.</summary>
public static class ReservationCommands
{
    public static IEnumerable<Command> Build(CommandFactory f)
    {
        yield return Reserve(f);
        yield return Release(f);
        yield return List(f);
    }

    private static Command Reserve(CommandFactory f)
    {
        var patterns = new Argument<string[]>("pattern") { Description = "Percorsi o glob da prenotare (es. src/auth/**)", Arity = ArgumentArity.OneOrMore };
        var reason = new Option<string?>("--reason") { Description = "Perché li prenoti" };
        var ttl = new Option<int>("--ttl") { Description = "Durata in minuti (default 120)", DefaultValueFactory = _ => 120 };
        var command = f.Create("reserve", "Prenota file su cui stai lavorando, per evitare modifiche in parallelo", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                ReservationDto r;
                try
                {
                    r = await api.ReserveAsync(project.Id, new ReserveFilesRequest
                    {
                        Patterns = ctx.Parse.GetValue(patterns)!,
                        Reason = ctx.Parse.GetValue(reason),
                        TtlMinutes = ctx.Parse.GetValue(ttl),
                    }, ct);
                }
                catch (CliException ex) when (ex.Code == ErrorCodes.ReservationConflict)
                {
                    throw new CliException(ex.Code, ex.Message + DescribeConflicts(ex), ex.Details);
                }
                ctx.Printer.Result(r, () => ctx.Printer.Line(
                    $"Prenotato [{r.Id}] {string.Join(", ", r.Patterns)} fino alle {Time(r.ExpiresAt)}. Rilascia con `team release {r.Id}`."));
            }
            return 0;
        });
        command.Add(patterns);
        command.Add(reason);
        command.Add(ttl);
        return command;
    }

    private static Command Release(CommandFactory f)
    {
        var id = new Argument<string>("id") { Description = "Id della prenotazione" };
        var command = f.Create("release", "Rilascia una prenotazione", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var reservation = ctx.Parse.GetValue(id)!;
                await api.ReleaseAsync(project.Id, reservation, ct);
                ctx.Printer.Result(new { id = reservation, released = true }, () => ctx.Printer.Line($"Prenotazione {reservation} rilasciata."));
            }
            return 0;
        });
        command.Add(id);
        return command;
    }

    private static Command List(CommandFactory f) =>
        f.Create("reservations", "Elenca le prenotazioni di file", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var list = await api.ListReservationsAsync(project.Id, ct);
                ctx.Printer.Result(list, () =>
                {
                    var active = list.Where(r => r.Active).ToList();
                    if (active.Count == 0)
                    {
                        ctx.Printer.Line("Nessuna prenotazione attiva.");
                    }
                    foreach (var r in active)
                    {
                        ctx.Printer.Line($"{r.Id}  {r.Agent,-12} fino alle {Time(r.ExpiresAt)}  {string.Join(", ", r.Patterns)}"
                            + (r.Reason is null ? "" : $"  ({r.Reason})"));
                    }
                });
            }
            return 0;
        });

    /// <summary>" In uso: dev-1 → src/auth/** fino alle 14:30; …" dai details.conflicts del server.</summary>
    private static string DescribeConflicts(CliException ex)
    {
        if (ex.Details?["conflicts"] is not { } node)
        {
            return "";
        }
        var conflicts = node.Deserialize<List<ReservationConflictDto>>(TeamJson.Options) ?? [];
        return conflicts.Count == 0 ? ""
            : " In uso: " + string.Join("; ", conflicts.Select(c => $"{c.Agent} → {string.Join(", ", c.Patterns)} fino alle {Time(c.ExpiresAt)}"))
              + ". Coordinati con chi li tiene o attendi la scadenza.";
    }

    private static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
}
