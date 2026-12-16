using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using AgentTeam.Cli.Output;
using AgentTeam.Contracts;

namespace AgentTeam.Cli.Commands;

/// <summary>File reservations: `team reserve`, `team release`, `team reservations`.</summary>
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
        var patterns = new Argument<string[]>("pattern") { Description = "Paths or globs to reserve (e.g. src/auth/**)", Arity = ArgumentArity.OneOrMore };
        var reason = new Option<string?>("--reason") { Description = "Why you are reserving them" };
        var ttl = new Option<int>("--ttl") { Description = "Duration in minutes (default 120)", DefaultValueFactory = _ => 120 };
        var command = f.Create("reserve", "Reserve files you are working on, to avoid parallel changes", async (ctx, ct) =>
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
                    $"Reserved [{r.Id}] {Patterns(r.Patterns)} until {Time(r.ExpiresAt)}. Release with `team release {r.Id}`."));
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
        var id = new Argument<string>("id") { Description = "Reservation id" };
        var command = f.Create("release", "Release a reservation", async (ctx, ct) =>
        {
            var (api, project) = await ctx.AuthenticatedAsync(ct);
            using (api)
            {
                var reservation = ctx.Parse.GetValue(id)!;
                await api.ReleaseAsync(project.Id, reservation, ct);
                ctx.Printer.Result(new { id = reservation, released = true }, () => ctx.Printer.Line($"Reservation {reservation} released."));
            }
            return 0;
        });
        command.Add(id);
        return command;
    }

    private static Command List(CommandFactory f) =>
        f.Create("reservations", "List file reservations", async (ctx, ct) =>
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
                        ctx.Printer.Line("No active reservations.");
                    }
                    foreach (var r in active)
                    {
                        ctx.Printer.Line($"{r.Id}  {r.Agent,-12} until {Time(r.ExpiresAt)}  {Patterns(r.Patterns)}"
                            + (r.Reason is null ? "" : $"  ({Printer.OneLine(r.Reason)})"));
                    }
                });
            }
            return 0;
        });

    /// <summary>The patterns, comma-separated, each on one line (stored before 0.4 they may hold line breaks, T-22).</summary>
    private static string Patterns(IEnumerable<string> patterns) => string.Join(", ", patterns.Select(Printer.OneLine));

    /// <summary>" In use: dev-1 → src/auth/** until 14:30; …" from the server's details.conflicts.</summary>
    private static string DescribeConflicts(CliException ex)
    {
        if (ex.Details?["conflicts"] is not { } node)
        {
            return "";
        }
        var conflicts = node.Deserialize<List<ReservationConflictDto>>(TeamJson.Options) ?? [];
        return conflicts.Count == 0 ? ""
            : " In use: " + string.Join("; ", conflicts.Select(c => $"{c.Agent} → {Patterns(c.Patterns)} until {Time(c.ExpiresAt)}"))
              + ". Coordinate with whoever holds them or wait for them to expire.";
    }

    private static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
}
