using AgentTeam.Cli.Output;

namespace AgentTeam.Cli.Commands;

internal static class RunnerTable
{
    internal static void Write(CommandContext ctx, IEnumerable<string[]> rows, bool hasUsage)
    {
        string[] header = ["AGENT", "STATE", "CLI", "SESSION", "LAST TURN", "TURNS/H", "RESETS/DAY", "PERMISSION", "ERROR"];
        if (!hasUsage)
        {
            header[^1] += "  (usage unavailable)";
        }
        var cells = rows.Prepend(header).ToList();
        var widths = Enumerable.Range(0, header.Length - 1).Select(i => cells.Max(c => c[i].Length)).ToList();
        var color = ctx.Env.OutputIsTerminal && string.IsNullOrEmpty(ctx.Env.Variable("NO_COLOR"));
        foreach (var row in cells)
        {
            var padded = row.Take(header.Length - 1).Select((c, i) => c.PadRight(widths[i])).Append(row[^1]).ToArray();
            if (color && ctx.Env.Out is TerminalWriter terminal && row[1].StartsWith("attached (", StringComparison.Ordinal))
            {
                terminal.Write(padded[0] + "  ");
                terminal.WriteAttention(row[1]);
                terminal.WriteLine(new string(' ', widths[1] - row[1].Length + 2) + string.Join("  ", padded.Skip(2)).TrimEnd());
            }
            else ctx.Printer.Line(string.Join("  ", padded).TrimEnd());
        }
    }
}
